namespace BinaryVibrance.Kaldra.Graph;

/// <summary>
/// A piece of text kept inside a picture's file, beside its pixels, where the format keeps its metadata: a text chunk of a
/// PNG (<see cref="PngWriter"/>), or a string attribute of an OpenEXR file (<see cref="ExrWriter"/>).
/// </summary>
/// <param name="Keyword">
/// What the text is. A PNG takes 1 to 79 printable Latin-1 characters, with no space at either end or beside another, and any
/// number of texts under one keyword; the format names some that tools know, such as <c>Comment</c>, <c>Title</c>,
/// <c>Author</c> and <c>Software</c>. An OpenEXR file takes 1 to 31 bytes of UTF-8, each once, and none its header already
/// has or keeps for the file's layout (<c>type</c>, <c>version</c>, <c>tiles</c>, <c>chunkCount</c>); tools know
/// <c>comments</c>, <c>owner</c> and <c>capDate</c>.
/// </param>
/// <param name="Text">The text, in any language. Lines end in a line feed.</param>
public readonly record struct ImageText(string Keyword, string Text);
