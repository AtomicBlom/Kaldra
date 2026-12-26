using System.Text.Json;
using System.Text.RegularExpressions;

using BinaryVibrance.Kaldra.Graph;

namespace BinaryVibrance.Kaldra.Backend.Metal;

/// <summary>
/// Where a technique's resources go, read from Slang's Metal reflection sidecar (<c>.metal.json</c>). Metal numbers
/// textures, samplers and buffers each from 0, and Slang gives every entry point the module's whole parameter list at the
/// same indices, so one set of indices serves the vertex, fragment and compute stages alike. A combined
/// <c>Sampler2D</c> takes a texture index and a sampler index; the push-constant block is a buffer, found by the
/// <c>KaldraPushConstant</c> attribute <c>KALDRA_PUSH_CONSTANT</c> puts on it under <c>KALDRA_METAL</c>.
/// <para>
/// Each kind's slots are listed in declaration order, which is the order a pass supplies them in (sampled textures,
/// storage, uniform buffers), as on the other backends.
/// </para>
/// </summary>
internal sealed partial class MetalBindingModel
{
	/// <summary>The attribute <c>KALDRA_PUSH_CONSTANT</c> carries on the Metal target.</summary>
	private const string PushAttribute = "KaldraPushConstant";

	/// <summary>The push channel holds at most sixteen floats, on every backend.</summary>
	public const int PushBlockSize = 16 * sizeof(float);

	/// <summary>Each sampled texture's texture index, in declaration order.</summary>
	public int[] SampledTextures { get; private init; } = [];

	/// <summary>Each sampled texture's sampler index (its combined sampler's), or -1 for a texture declared with none.</summary>
	public int[] SampledSamplers { get; private init; } = [];

	/// <summary>Whether each sampled texture is read by comparison (a <c>depth2d</c> or <c>depthcube</c> in the Metal source).</summary>
	public bool[] SampledCompared { get; private init; } = [];

	/// <summary>Samplers declared on their own (a <c>SamplerState</c>), which take the technique's sampler.</summary>
	public int[] LooseSamplers { get; private init; } = [];

	/// <summary>Each read-write texture's texture index, in declaration order.</summary>
	public int[] StorageImages { get; private init; } = [];

	/// <summary>Each constant buffer's buffer index, in declaration order (the push block is not among them).</summary>
	public int[] UniformBuffers { get; private init; } = [];

	/// <summary>Each storage buffer's buffer index, in declaration order.</summary>
	public int[] StorageBuffers { get; private init; } = [];

	/// <summary>Whether each storage buffer is read-only.</summary>
	public bool[] StorageBufferReadOnly { get; private init; } = [];

	/// <summary>The push block's buffer index, or -1 when the technique has none.</summary>
	public int PushBuffer { get; private init; } = -1;

	/// <summary>Bytes the push block is bound with: <see cref="PushBlockSize"/> when there is one, else 0.</summary>
	public int PushByteSize => PushBuffer >= 0 ? PushBlockSize : 0;

	/// <summary>One past the highest buffer index the shader uses: vertex buffers bind from the top of Metal's 31
	/// buffer slots down, so they never meet the shader's own.</summary>
	public int BufferSlotsUsed { get; private init; }

	/// <summary>The same bindings in the neutral form, which the shared checks and the material layout read.</summary>
	public ShaderReflection Reflection { get; private init; }

	/// <summary>The <see cref="Reflection"/> indices of the sampled textures read by comparison, for <see cref="ShaderBindingMap.From"/>.</summary>
	public IReadOnlySet<int> ComparedBindings { get; private init; } = new HashSet<int>();

	public int ComparedCount => SampledCompared.Count(c => c);

	/// <summary>Parse a technique's sidecar. With none, the technique binds nothing.</summary>
	public static MetalBindingModel Parse(byte[]? reflectionJson, string metalSource)
	{
		if (reflectionJson is null)
			return new MetalBindingModel { Reflection = ShaderReflection.FromBindings([], ShaderBindingTarget.Metal) };

		var depthTextures = DepthTextureIndices(metalSource);
		List<int> sampledTextures = [], sampledSamplers = [], looseSamplers = [], storageImages = [], uniforms = [], storage = [];
		List<bool> compared = [], readOnly = [];
		List<ShaderBinding> neutral = [];
		HashSet<int> comparedBindings = [];
		var push = -1;
		var maxBuffer = -1;

		using var doc = JsonDocument.Parse(reflectionJson);
		RejectBareDepthOutput(doc.RootElement);

		if (doc.RootElement.TryGetProperty("parameters", out var parameters) && parameters.ValueKind == JsonValueKind.Array)
		{
			var ordinal = 0;
			foreach (var p in parameters.EnumerateArray())
			{
				if (!p.TryGetProperty("type", out var type) || !type.TryGetProperty("kind", out var kindElement))
					continue;
				var name = p.TryGetProperty("name", out var n) ? n.GetString() ?? "" : "";
				var kind = kindElement.GetString();
				var (textureIndex, samplerIndex, bufferIndex) = Indices(p);

				// A global uniform rides Slang's GlobalParams buffer, whose index only the source gives. The push block is
				// the one global uniform a Kaldra shader declares, so it must sit at the buffer's start.
				if (p.TryGetProperty("binding", out var global) && global.TryGetProperty("kind", out var globalKind) && globalKind.GetString() == "uniform")
				{
					if (!HasAttribute(p, PushAttribute))
						throw new MetalException($"Shader parameter '{name}' is a bare global uniform; declare it in a ConstantBuffer, or as KALDRA_PUSH_CONSTANT.");
					if (global.TryGetProperty("offset", out var offset) && offset.GetInt32() != 0)
						throw new MetalException($"Push block '{name}' is not at the start of the shader's global uniforms.");
					push = GlobalParamsBuffer(metalSource, name);
					maxBuffer = Math.Max(maxBuffer, push);
					continue;
				}

				if (kind == "constantBuffer")
				{
					maxBuffer = Math.Max(maxBuffer, bufferIndex);
					if (HasAttribute(p, PushAttribute))
					{
						push = bufferIndex;
						continue;
					}
					uniforms.Add(bufferIndex);
					neutral.Add(new ShaderBinding(name, ordinal++, ShaderBindingKind.UniformBuffer, ByteSize: ConstantBufferByteSize(type)));
					continue;
				}
				if (kind == "samplerState")
				{
					looseSamplers.Add(samplerIndex);
					continue;
				}
				if (kind != "resource")
					continue;

				var baseShape = type.TryGetProperty("baseShape", out var shape) ? shape.GetString() : null;
				var readWrite = type.TryGetProperty("access", out var access) && access.GetString() == "readWrite";
				if (baseShape is "structuredBuffer" or "byteAddressBuffer")
				{
					maxBuffer = Math.Max(maxBuffer, bufferIndex);
					storage.Add(bufferIndex);
					readOnly.Add(!readWrite);
					neutral.Add(new ShaderBinding(name, ordinal++, readWrite ? ShaderBindingKind.StorageBufferReadWrite : ShaderBindingKind.StorageBufferReadOnly));
				}
				else if (readWrite)
				{
					storageImages.Add(textureIndex);
					neutral.Add(new ShaderBinding(name, ordinal++, ShaderBindingKind.StorageImage));
				}
				else
				{
					sampledTextures.Add(textureIndex);
					sampledSamplers.Add(samplerIndex);
					var isCompared = depthTextures.Contains(textureIndex);
					compared.Add(isCompared);
					if (isCompared)
						comparedBindings.Add(ordinal);
					neutral.Add(new ShaderBinding(name, ordinal++, ShaderBindingKind.SampledTexture, Dimension: SampledShapes.DimensionOf(type)));
				}
			}
		}

		return new MetalBindingModel
		{
			SampledTextures = [.. sampledTextures],
			SampledSamplers = [.. sampledSamplers],
			SampledCompared = [.. compared],
			LooseSamplers = [.. looseSamplers],
			StorageImages = [.. storageImages],
			UniformBuffers = [.. uniforms],
			StorageBuffers = [.. storage],
			StorageBufferReadOnly = [.. readOnly],
			PushBuffer = push,
			BufferSlotsUsed = maxBuffer + 1,
			Reflection = ShaderReflection.FromBindings(neutral, ShaderBindingTarget.Metal),
			ComparedBindings = comparedBindings,
		};
	}

	// Slang's Metal target writes a fragment entry's bare float returned as a depth semantic (SV_Depth, or the conservative
	// SV_DepthGreaterEqual and SV_DepthLessEqual) to colour 0, so the depth it means to write never reaches the depth target
	// and nothing says so. Returned in a struct, it is written as depth.
	private static void RejectBareDepthOutput(JsonElement root)
	{
		if (!root.TryGetProperty("entryPoints", out var entryPoints) || entryPoints.ValueKind != JsonValueKind.Array)
			return;
		foreach (var entry in entryPoints.EnumerateArray())
		{
			if (!entry.TryGetProperty("result", out var result) || !result.TryGetProperty("semanticName", out var semantic))
				continue;
			var semanticName = semantic.GetString();
			if (semanticName is null || !semanticName.StartsWith("SV_DEPTH", StringComparison.OrdinalIgnoreCase))
				continue;
			var name = entry.TryGetProperty("name", out var n) ? n.GetString() : "?";
			throw new MetalException(
				$"Entry point '{name}' returns its depth bare (': {semanticName}' on the function), which Slang compiles for Metal as a colour output. " +
				$"Return a struct with a 'float depth : {semanticName};' field instead.");
		}
	}

	// A parameter's texture, sampler and buffer index: one "binding", or a "bindings" list for a combined texture-sampler.
	// Slang reports a structured buffer's buffer index under the kind "constantBuffer" on this target, so any kind that is
	// neither a texture nor a sampler is read as the buffer index.
	private static (int Texture, int Sampler, int Buffer) Indices(JsonElement parameter)
	{
		int texture = -1, sampler = -1, buffer = -1;
		void Read(JsonElement binding)
		{
			var index = binding.TryGetProperty("index", out var i) ? i.GetInt32() : -1;
			switch (binding.TryGetProperty("kind", out var k) ? k.GetString() : null)
			{
				case "shaderResource" or "unorderedAccess": texture = index; break;
				case "samplerState": sampler = index; break;
				default: buffer = index; break;
			}
		}
		if (parameter.TryGetProperty("binding", out var single))
			Read(single);
		if (parameter.TryGetProperty("bindings", out var list) && list.ValueKind == JsonValueKind.Array)
			foreach (var binding in list.EnumerateArray())
				Read(binding);
		return (texture, sampler, buffer);
	}

	private static bool HasAttribute(JsonElement parameter, string attribute)
	{
		if (!parameter.TryGetProperty("userAttribs", out var attributes) || attributes.ValueKind != JsonValueKind.Array)
			return false;
		foreach (var a in attributes.EnumerateArray())
			if (a.TryGetProperty("name", out var name) && name.GetString() == attribute)
				return true;
		return false;
	}

	private static int ConstantBufferByteSize(JsonElement type) =>
		type.TryGetProperty("elementVarLayout", out var layout) && layout.TryGetProperty("binding", out var binding) && binding.TryGetProperty("size", out var size)
			? size.GetInt32()
			: 0;

	// The texture indices declared as depth textures, which Metal samples by comparison: the reflection calls them
	// textures like any other, so the emitted source is what tells them apart.
	private static HashSet<int> DepthTextureIndices(string metalSource)
	{
		var indices = new HashSet<int>();
		foreach (Match m in DepthTexture().Matches(metalSource))
			indices.Add(int.Parse(m.Groups["n"].Value, System.Globalization.CultureInfo.InvariantCulture));
		return indices;
	}

	// The buffer index of the GlobalParams block Slang gathers a module's global uniforms into, as an entry point declares it.
	private static int GlobalParamsBuffer(string metalSource, string pushName)
	{
		var match = GlobalParams().Match(metalSource);
		return match.Success
			? int.Parse(match.Groups["n"].Value, System.Globalization.CultureInfo.InvariantCulture)
			: throw new MetalException($"Push block '{pushName}' is a global uniform, but the Metal source declares no GlobalParams buffer to find it in.");
	}

	// GlobalParams_0, or GlobalParams_natural_0 where Slang lays the block out in Metal's natural layout (a matrix in it).
	[GeneratedRegex(@"GlobalParams(?:_[A-Za-z]+)?_\d+\s+constant\s*\*\s*\w+\s*\[\[buffer\((?<n>\d+)\)\]\]")]
	private static partial Regex GlobalParams();

	[GeneratedRegex(@"depth(?:2d|cube)(?:_array)?<[^>]*>\s+\w+\s*\[\[texture\((?<n>\d+)\)\]\]")]
	private static partial Regex DepthTexture();
}
