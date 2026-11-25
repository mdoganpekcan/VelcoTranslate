using System.Buffers;

namespace VelcoTranslate.Core.Patching;

public static class TurkishAsciiFallback
{
    private static readonly SearchValues<char> TurkishChars =
        SearchValues.Create("çÇğĞıİöÖşŞüÜ");

    public static string Apply(string input)
    {
        ArgumentNullException.ThrowIfNull(input);

        if (input.Length == 0 || input.AsSpan().IndexOfAny(TurkishChars) < 0)
        {
            return input;
        }

        return string.Create(input.Length, input, static (destination, source) =>
        {
            for (int i = 0; i < source.Length; i++)
            {
                destination[i] = source[i] switch
                {
                    'ç' => 'c',
                    'Ç' => 'C',
                    'ğ' => 'g',
                    'Ğ' => 'G',
                    'ı' => 'i',
                    'İ' => 'I',
                    'ö' => 'o',
                    'Ö' => 'O',
                    'ş' => 's',
                    'Ş' => 'S',
                    'ü' => 'u',
                    'Ü' => 'U',
                    var c => c
                };
            }
        });
    }
}
