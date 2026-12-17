using System.Text.Json;

namespace BinaryVibrance.Kaldra.Graph;

/// <summary>
/// Which location of an emitted shader each attribute of a technique's vertex streams feeds. Slang's WGSL target
/// renumbers vertex inputs, so the number the shader's author gave one (<c>[[vk::location(n)]]</c>, its place among the
/// streams' attributes) isn't the one it ends up at. A shader may read only some of the streams' attributes: those it
/// leaves out feed nothing.
/// </summary>
public static class VertexInputMap
{
	/// <summary>What an attribute the shader doesn't read feeds.</summary>
	public const int Unread = -1;

	/// <summary>
	/// The emitted location for each of <paramref name="attributes"/> attributes, per-vertex stream then per-instance.
	/// </summary>
	/// <param name="declared">The author's number for each input the shader has, in the order it declares them (<see cref="Declared"/>).</param>
	/// <param name="emitted">The location each was given, in the same order.</param>
	/// <param name="attributes">How many attributes the technique's streams have.</param>
	public static int[] Match(ReadOnlySpan<int> declared, ReadOnlySpan<int> emitted, int attributes)
	{
		// One for each: they line up as they're declared, whatever they're numbered.
		if (emitted.Length == attributes)
			return emitted.ToArray();

		var locations = new int[attributes];
		// Nothing to go by: as they come.
		if (emitted.Length == 0 || declared.Length != emitted.Length)
		{
			for (var i = 0; i < attributes; i++)
				locations[i] = i;
			return locations;
		}

		Array.Fill(locations, Unread);
		for (var i = 0; i < declared.Length; i++)
		{
			if ((uint)declared[i] >= (uint)attributes)
				throw new InvalidOperationException($"A vertex input is declared at location {declared[i]}, but the technique's vertex streams have only {attributes} attributes.");
			locations[declared[i]] = emitted[i];
		}
		return locations;
	}

	/// <summary>The author's number for each input of the vertex stage, in the order they're declared, from <c>slangc -reflection-json</c>'s sidecar.</summary>
	public static int[] Declared(byte[] reflectionJson)
	{
		using var doc = JsonDocument.Parse(reflectionJson);
		var declared = new List<int>();
		if (!doc.RootElement.TryGetProperty("entryPoints", out var entries) || entries.ValueKind != JsonValueKind.Array)
			return [];
		foreach (var entry in entries.EnumerateArray())
		{
			if (entry.TryGetProperty("stage", out var stage) && stage.GetString() == "vertex"
				&& entry.TryGetProperty("parameters", out var parameters) && parameters.ValueKind == JsonValueKind.Array)
			{
				foreach (var parameter in parameters.EnumerateArray())
					Add(parameter, 0);
			}
		}
		return [.. declared];

		// A struct's fields are numbered from its own first.
		void Add(JsonElement input, int from)
		{
			if (!input.TryGetProperty("binding", out var binding) || !binding.TryGetProperty("kind", out var kind) || kind.GetString() != "varyingInput")
				return;
			var at = from + (binding.TryGetProperty("index", out var index) ? index.GetInt32() : 0);
			if (input.TryGetProperty("type", out var type) && type.TryGetProperty("fields", out var fields) && fields.ValueKind == JsonValueKind.Array)
			{
				foreach (var field in fields.EnumerateArray())
					Add(field, at);
			}
			else
			{
				declared.Add(at);
			}
		}
	}
}
