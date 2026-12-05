using System.Text;
using FolioEdit.Core.Text;

namespace FolioEdit.Core.Tests;

public class EncodingTests
{
    private const string Korean = "안녕하세요, FolioEdit!\r\n두 번째 줄 · 한글 텍스트\r\n끝";

    private static byte[] Cp949(string s) => TextEncodings.Cp949.GetBytes(s);

    private static (byte[] Utf8, TextReadResult Result) ReadAll(byte[] file, TextEncodingKind? forced = null, int chunk = 64 * 1024)
    {
        var sink = new MemoryUtf8Sink();
        var result = TextFileReader.Read(new MemoryStream(file), sink, forced, chunk);
        return (sink.ToArray(), result);
    }

    private static byte[] WriteAll(byte[] utf8, TextFormat format)
    {
        var ms = new MemoryStream();
        TextEncoder.Write(new MemoryContent(utf8), format, ms);
        return ms.ToArray();
    }

    public static TheoryData<string, TextEncodingKind, bool> Cases => new()
    {
        { "utf8", TextEncodingKind.Utf8, false },
        { "utf8bom", TextEncodingKind.Utf8, true },
        { "utf16le", TextEncodingKind.Utf16LE, true },
        { "utf16be", TextEncodingKind.Utf16BE, true },
        { "cp949", TextEncodingKind.Cp949, false },
    };

    private static byte[] Encode(string text, TextEncodingKind kind, bool bom)
    {
        var body = TextEncodings.Get(kind).GetBytes(text);
        return bom ? [.. TextEncodings.Bom(kind), .. body] : body;
    }

    [Theory]
    [MemberData(nameof(Cases))]
    public void Detects_and_round_trips_bytes(string name, TextEncodingKind kind, bool bom)
    {
        _ = name;
        byte[] file = Encode(Korean, kind, bom);
        foreach (int chunk in new[] { 16, 17, 64 * 1024 })
        {
            var (utf8, result) = ReadAll(file, chunk: chunk);
            Assert.Equal(kind, result.Format.Encoding);
            Assert.Equal(bom, result.Format.HasBom);
            Assert.Equal(Korean, Encoding.UTF8.GetString(utf8));
            Assert.Equal(LineEnding.CrLf, result.Format.LineEnding);
            Assert.Equal(file.Length, result.Stamp.Length);
            Assert.Equal(file, WriteAll(utf8, result.Format));
        }
    }

    [Fact]
    public void Cp949_without_bom_is_flagged_ambiguous()
    {
        var (_, result) = ReadAll(Cp949(Korean));
        Assert.Equal(TextEncodingKind.Cp949, result.Format.Encoding);
        Assert.True(result.IsAmbiguous);
    }

    [Fact]
    public void Utf8_and_ascii_are_not_ambiguous()
    {
        Assert.False(ReadAll(Encoding.UTF8.GetBytes(Korean)).Result.IsAmbiguous);
        var ascii = ReadAll("plain\nascii\n"u8.ToArray()).Result;
        Assert.Equal(TextEncodingKind.Utf8, ascii.Format.Encoding);
        Assert.False(ascii.IsAmbiguous);
        Assert.Equal(LineEnding.Lf, ascii.Format.LineEnding);
    }

    [Fact]
    public void Cp949_crlf_bytes_are_preserved_exactly()
    {
        // Long enough to cross many chunk boundaries, including splits inside a double-byte character.
        var sb = new StringBuilder();
        for (int i = 0; i < 2000; i++) sb.Append("줄 ").Append(i).Append(" 가나다라마바사 abc\r\n");
        byte[] file = Cp949(sb.ToString());
        var (utf8, result) = ReadAll(file, chunk: 333);
        Assert.Equal(TextEncodingKind.Cp949, result.Format.Encoding);
        Assert.Equal(LineEnding.CrLf, result.Format.LineEnding);
        Assert.Equal(2000, CountLines(utf8));
        Assert.Equal(file, WriteAll(utf8, result.Format));
    }

    [Fact]
    public void Invalid_utf8_late_in_file_restarts_as_cp949()
    {
        byte[] file = [.. Encoding.ASCII.GetBytes(new string('a', 5000)), .. Cp949("한글")];
        var (utf8, result) = ReadAll(file, chunk: 1024);
        Assert.Equal(TextEncodingKind.Cp949, result.Format.Encoding);
        Assert.Equal(new string('a', 5000) + "한글", Encoding.UTF8.GetString(utf8));
    }

    [Fact]
    public void Forced_encoding_overrides_detection()
    {
        byte[] file = Encoding.UTF8.GetBytes("한글");
        var (utf8, result) = ReadAll(file, TextEncodingKind.Cp949);
        Assert.Equal(TextEncodingKind.Cp949, result.Format.Encoding);
        Assert.NotEqual("한글", Encoding.UTF8.GetString(utf8));
    }

    [Fact]
    public void Utf16_without_bom_is_guessed_and_ambiguous()
    {
        byte[] file = Encoding.Unicode.GetBytes("hello world, plain text\r\n");
        var (utf8, result) = ReadAll(file);
        Assert.Equal(TextEncodingKind.Utf16LE, result.Format.Encoding);
        Assert.False(result.Format.HasBom);
        Assert.True(result.IsAmbiguous);
        Assert.Equal("hello world, plain text\r\n", Encoding.UTF8.GetString(utf8));
    }

    [Theory]
    [InlineData("a\nb\nc\r\n", LineEnding.Lf)]
    [InlineData("a\r\nb\r\nc\n", LineEnding.CrLf)]
    [InlineData("a\rb\rc", LineEnding.Cr)]
    [InlineData("no breaks", LineEnding.CrLf)]
    public void Detects_dominant_line_ending(string text, LineEnding expected)
    {
        Assert.Equal(expected, ReadAll(Encoding.UTF8.GetBytes(text), chunk: 16).Result.Format.LineEnding);
    }

    [Fact]
    public void Crlf_split_across_chunks_counts_once()
    {
        // chunk of 16: "\r" ends the first chunk, "\n" starts the next
        var text = new string('x', 15) + "\r\n" + new string('y', 15) + "\r\n";
        var r = ReadAll(Encoding.UTF8.GetBytes(text), chunk: 16).Result;
        Assert.Equal(LineEnding.CrLf, r.Format.LineEnding);
    }

    [Fact]
    public void Finds_characters_not_representable_in_cp949()
    {
        byte[] utf8 = Encoding.UTF8.GetBytes("가나 😀 ok ☃ 끝");
        var report = TextEncoder.FindUnrepresentable(new MemoryContent(utf8), TextEncodingKind.Cp949);
        Assert.Equal(2, report.Count); // the emoji and U+2603 are both outside CP949
        Assert.Equal("😀", report.Samples[0].Text);
        Assert.Equal("☃", report.Samples[1].Text);
        Assert.Equal(Encoding.UTF8.GetByteCount("가나 "), report.Samples[0].Utf8Offset);

        Assert.True(TextEncoder.FindUnrepresentable(new MemoryContent(utf8), TextEncodingKind.Utf16LE).IsEmpty);
        Assert.True(TextEncoder.FindUnrepresentable(new MemoryContent(Encoding.UTF8.GetBytes("한글 abc")), TextEncodingKind.Cp949).IsEmpty);
    }

    [Fact]
    public void Unrepresentable_check_handles_sequence_split_between_segments()
    {
        byte[] utf8 = Encoding.UTF8.GetBytes("ab😀cd");
        var content = new SplitContent(utf8, 4); // split in the middle of the emoji
        var report = TextEncoder.FindUnrepresentable(content, TextEncodingKind.Cp949);
        Assert.Equal(1, report.Count);
        Assert.Equal(2, report.Samples[0].Utf8Offset);
    }

    [Fact]
    public void Writer_handles_split_segments_for_transcoding()
    {
        byte[] utf8 = Encoding.UTF8.GetBytes(Korean);
        var ms = new MemoryStream();
        TextEncoder.Write(new SplitContent(utf8, 5), new TextFormat(TextEncodingKind.Cp949, false, LineEnding.CrLf), ms);
        Assert.Equal(Cp949(Korean), ms.ToArray());
    }

    private static int CountLines(byte[] utf8) => utf8.Count(b => b == (byte)'\n');

    private sealed class SplitContent(byte[] data, int at) : IUtf8Content
    {
        public long Length => data.Length;
        public int SegmentCount => 2;
        public ReadOnlySpan<byte> GetSegment(int index) => index == 0 ? data.AsSpan(0, at) : data.AsSpan(at);
    }
}
