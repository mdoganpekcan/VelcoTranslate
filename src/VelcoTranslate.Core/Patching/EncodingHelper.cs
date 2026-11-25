using System.Buffers;
using System.Text;

namespace VelcoTranslate.Core.Patching;

public sealed record DetectedFileText(string Content, Encoding Encoding, string NewLine);

public static class EncodingHelper
{
    private static readonly SearchValues<char> NonLatin1TurkishChars =
        SearchValues.Create("ğĞıİşŞ");
    public static DetectedFileText ReadWithEncoding(string filePath)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(filePath);
        byte[] bytes = File.ReadAllBytes(filePath);
        return DecodeBytes(bytes);
    }

    public static DetectedFileText DecodeBytes(byte[] bytes)
    {
        ArgumentNullException.ThrowIfNull(bytes);

        Encoding encoding;
        string content;

        if (bytes.Length >= 3 && bytes[0] == 0xEF && bytes[1] == 0xBB && bytes[2] == 0xBF)
        {
            encoding = new UTF8Encoding(encoderShouldEmitUTF8Identifier: true, throwOnInvalidBytes: false);
            content = encoding.GetString(bytes, 3, bytes.Length - 3);
        }
        else if (bytes.Length >= 2 && bytes[0] == 0xFF && bytes[1] == 0xFE)
        {
            encoding = new UnicodeEncoding(bigEndian: false, byteOrderMark: true);
            content = encoding.GetString(bytes, 2, bytes.Length - 2);
        }
        else if (bytes.Length >= 2 && bytes[0] == 0xFE && bytes[1] == 0xFF)
        {
            encoding = new UnicodeEncoding(bigEndian: true, byteOrderMark: true);
            content = encoding.GetString(bytes, 2, bytes.Length - 2);
        }
        else
        {
            var strictUtf8 = new UTF8Encoding(encoderShouldEmitUTF8Identifier: false, throwOnInvalidBytes: true);
            try
            {
                content = strictUtf8.GetString(bytes);
                encoding = new UTF8Encoding(encoderShouldEmitUTF8Identifier: false);
            }
            catch (DecoderFallbackException)
            {
                encoding = Encoding.Latin1;
                content = encoding.GetString(bytes);
            }
        }

        string newLine = content.Contains("\r\n", StringComparison.Ordinal) ? "\r\n" : "\n";
        return new DetectedFileText(content, encoding, newLine);
    }

    public static byte[] EncodeBytes(string content, Encoding encoding)
    {
        ArgumentNullException.ThrowIfNull(content);
        ArgumentNullException.ThrowIfNull(encoding);

        string safeContent = PrepareContentForEncoding(content, encoding);
        byte[] preamble = encoding.GetPreamble();
        byte[] body = encoding.GetBytes(safeContent);

        if (preamble.Length == 0)
        {
            return body;
        }

        byte[] combined = new byte[preamble.Length + body.Length];
        Buffer.BlockCopy(preamble, 0, combined, 0, preamble.Length);
        Buffer.BlockCopy(body, 0, combined, preamble.Length, body.Length);
        return combined;
    }

    private static string PrepareContentForEncoding(string content, Encoding encoding)
    {
        if (!encoding.IsSingleByte || encoding.CodePage == 1254 || encoding.CodePage == 28599)
        {
            return content;
        }

        if (encoding.CodePage == 20127)
        {
            return TurkishAsciiFallback.Apply(content);
        }

        if (content.Length == 0 || content.AsSpan().IndexOfAny(NonLatin1TurkishChars) < 0)
        {
            return content;
        }

        return string.Create(content.Length, content, static (destination, source) =>
        {
            for (int i = 0; i < source.Length; i++)
            {
                destination[i] = source[i] switch
                {
                    'ğ' => 'g',
                    'Ğ' => 'G',
                    'ı' => 'i',
                    'İ' => 'I',
                    'ş' => 's',
                    'Ş' => 'S',
                    var c => c
                };
            }
        });
    }
}
