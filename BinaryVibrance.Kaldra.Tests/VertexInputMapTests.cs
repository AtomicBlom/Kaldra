using System.Text;
using BinaryVibrance.Kaldra.Graph;

namespace BinaryVibrance.Kaldra.Tests;

/// <summary>
/// Slang's WGSL target renumbers vertex inputs, and a shader may declare only some of its technique's attributes (a depth or
/// id pass that reads an instance's transform but not its colour). <see cref="VertexInputMap"/> gives each attribute the
/// location it feeds, or none.
/// </summary>
public class VertexInputMapTests
{
	[Test]
	public void A_shader_that_reads_every_attribute_takes_them_in_the_order_it_declares_them() =>
		VertexInputMap.Match([0, 1, 2, 3], [0, 3, 1, 2], attributes: 4).ShouldBe([0, 3, 1, 2]);

	[Test]
	public void A_shader_that_reads_some_takes_each_by_its_declared_location()
	{
		// As Slang 2026 numbers a position, four transform rows and an id out of eleven attributes
		VertexInputMap.Match([0, 4, 5, 6, 7, 9], [0, 4, 1, 2, 3, 5], attributes: 11)
			.ShouldBe([0, -1, -1, -1, 4, 1, 2, 3, -1, 5, -1]);
	}

	[Test]
	public void With_nothing_to_go_by_they_are_taken_as_they_come()
	{
		VertexInputMap.Match([], [], attributes: 3).ShouldBe([0, 1, 2]);
		VertexInputMap.Match([], [0, 1], attributes: 3).ShouldBe([0, 1, 2]);
	}

	[Test]
	public void An_input_past_the_streams_attributes_throws() =>
		Should.Throw<InvalidOperationException>(() => VertexInputMap.Match([0, 7], [0, 1], attributes: 4)).Message.ShouldContain("location 7");

	[Test]
	public void Declared_locations_are_read_from_the_vertex_stage_alone()
	{
		const string json = """
			{"entryPoints": [
				{"name": "vertexMain", "stage": "vertex", "parameters": [
					{"name": "input", "binding": {"kind": "varyingInput", "index": 0, "count": 10}, "type": {"kind": "struct", "fields": [
						{"name": "position", "type": {"kind": "vector"}, "binding": {"kind": "varyingInput", "index": 0}},
						{"name": "row0", "type": {"kind": "vector"}, "binding": {"kind": "varyingInput", "index": 4}},
						{"name": "marked", "type": {"kind": "vector"}, "binding": {"kind": "varyingInput", "index": 9}}]}},
					{"name": "vertexId", "semanticName": "SV_VERTEXID", "type": {"kind": "scalar"}}]},
				{"name": "fragmentMain", "stage": "fragment", "parameters": [
					{"name": "input", "binding": {"kind": "varyingInput", "index": 0}, "type": {"kind": "vector"}}]}]}
			""";
		VertexInputMap.Declared(Encoding.UTF8.GetBytes(json)).ShouldBe([0, 4, 9]);
	}
}
