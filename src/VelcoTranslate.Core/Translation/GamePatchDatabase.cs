using System.Text.Json;
using System.Text.RegularExpressions;
using VelcoTranslate.Core.Text;

namespace VelcoTranslate.Core.Translation;

public class GamePatchDatabase
{
    private readonly Dictionary<string, string> _exactDatabase = new(StringComparer.OrdinalIgnoreCase);
    private readonly Dictionary<string, string> _normalizedDatabase = new(StringComparer.OrdinalIgnoreCase);
    private readonly object _lock = new();

    public int TotalReplicas
    {
        get
        {
            lock (_lock) return _exactDatabase.Count;
        }
    }

    public GamePatchDatabase()
    {
        LoadBuiltinGamePackages();
    }

    private void LoadBuiltinGamePackages()
    {
        // Pre-populate with essential high-frequency gaming dialogues across major games
        // (Witcher 3, Cyberpunk, GTA V, Elden Ring, RDR2, CoD, God of War, Baldur's Gate 3)
        var builtinLines = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase)
        {
            // Witcher 3
            ["Wind's howling."] = "Rüzgar uluyor.",
            ["Looks like rain."] = "Yağmur yağacak gibi.",
            ["Damn, you're ugly."] = "Kahretsin, çok çirkinsin.",
            ["How about a round of Gwent?"] = "Bir el Gwent oynamaya ne dersin?",
            ["Place of power, gotta be."] = "Güç odağı olmalı, kesinlikle.",
            ["Silver for monsters, steel for humans."] = "Canavarlar için gümüş, insanlar için çelik.",
            ["Toss a coin to your Witcher."] = "Efsuncerinize bir sikke atın.",
            ["What now?"] = "Şimdi ne var?",
            ["Lambert, Lambert, what a prick."] = "Lambert, Lambert, tam bir pislik.",

            // Cyberpunk 2077
            ["Wake up, Samurai. We have a city to burn."] = "Uyan Samuray. Yakacak bir şehrimiz var.",
            ["Welcome to Night City."] = "Night City'ye hoş geldin.",
            ["Never fade away."] = "Asla kaybolup gitme.",
            ["Delta the fuck out!"] = "Hemen buradan toz ol!",
            ["Gotta flatline that gonk."] = "O ahmağın fişini çekmemiz gerek.",
            ["See you in the Major Leagues."] = "Büyük Lig'de görüşürüz.",
            ["Good morning, Night City!"] = "Günaydın Night City!",

            // GTA V
            ["Ah shit, here we go again."] = "Hah, işte yine başlıyoruz.",
            ["You forget a thousand things every day, pal."] = "Her gün binlerce şeyi unutursun dostum.",
            ["Surviving is winning, Franklin."] = "Hayatta kalmak kazanmaktır, Franklin.",
            ["Why did I move here? I guess it was the weather."] = "Neden buraya taşındım? Sanırım hava durumu yüzündendi.",

            // Elden Ring & Souls
            ["You Died"] = "ÖLDÜN",
            ["Foul Tarnished, in search of the Elden Ring."] = "Aşağılık Lekeli, Elden Yüzüğü'nün peşinde.",
            ["Put these foolish ambitions to rest."] = "Bu ahmakça hırslarını bir kenara bırak.",
            ["Praise the Sun!"] = "Güneşe Şükürler Olsun!",
            ["Tarnished, are we?"] = "Lekeliyiz, öyle mi?",
            ["Let me solo her."] = "Bırakın onu tek başıma halledeyim.",

            // Red Dead Redemption 2
            ["Outlaws from the West."] = "Batı'nın Kanun Kaçakları.",
            ["I have a plan, Arthur!"] = "Bir planım var Arthur!",
            ["We just need more money!"] = "Sadece biraz daha paraya ihtiyacımız var!",
            ["You're a good man, Arthur Morgan."] = "Sen iyi bir adamsın, Arthur Morgan.",
            ["We can't change what's done, we can only move on."] = "Yapılanı değiştiremeyiz, sadece yolumuza devam edebiliriz.",

            // Call of Duty
            ["Bravo Six, going dark."] = "Bravo Altı, sessizliğe bürünüyor.",
            ["Remember, no Russian."] = "Unutmayın, Rusça yok.",
            ["Mission failed, we'll get 'em next time."] = "Görev başarısız oldu, bir dahaki sefere hallederiz.",
            ["Soap trusted you. I thought I could too."] = "Soap sana güvendi. Ben de güvenebileceğimi sanmıştım.",
            ["Stay frosty."] = "Tetikte kalın."
        };

        lock (_lock)
        {
            foreach (var kvp in builtinLines)
            {
                AddDialogue(kvp.Key, kvp.Value);
            }
        }
    }

    public void AddDialogue(string english, string turkish)
    {
        if (string.IsNullOrWhiteSpace(english) || string.IsNullOrWhiteSpace(turkish)) return;

        string engClean = english.Trim();
        string trClean = turkish.Trim();

        _exactDatabase[engClean] = trClean;

        string normKey = NormalizeForSearch(engClean);
        if (!string.IsNullOrEmpty(normKey))
        {
            _normalizedDatabase[normKey] = trClean;
        }
    }

    public bool TryFindDialogue(string rawText, out string translatedText)
    {
        translatedText = string.Empty;
        if (string.IsNullOrWhiteSpace(rawText)) return false;

        string clean = rawText.Trim();

        lock (_lock)
        {
            // 1. Direct exact match
            if (_exactDatabase.TryGetValue(clean, out var exact))
            {
                translatedText = exact;
                return true;
            }

            // 2. Normalized match (without punctuation / casing)
            string normKey = NormalizeForSearch(clean);
            if (_normalizedDatabase.TryGetValue(normKey, out var normMatch))
            {
                translatedText = normMatch;
                return true;
            }

            // 3. High-confidence fuzzy match for minor OCR errors (>= 92% similarity)
            if (clean.Length > 10)
            {
                foreach (var kvp in _exactDatabase)
                {
                    if (Math.Abs(kvp.Key.Length - clean.Length) <= 4)
                    {
                        double sim = LevenshteinDistance.CalculateSimilarity(clean, kvp.Key);
                        if (sim >= 0.92)
                        {
                            translatedText = kvp.Value;
                            return true;
                        }
                    }
                }
            }

            return false;
        }
    }

    public int LoadJsonPatchFile(string filePath)
    {
        if (!File.Exists(filePath)) return 0;

        int added = 0;
        try
        {
            string content = File.ReadAllText(filePath);
            using var doc = JsonDocument.Parse(content);
            var root = doc.RootElement;

            lock (_lock)
            {
                if (root.ValueKind == JsonValueKind.Object)
                {
                    foreach (var prop in root.EnumerateObject())
                    {
                        string val = prop.Value.GetString() ?? prop.Value.ToString();
                        AddDialogue(prop.Name, val);
                        added++;
                    }
                }
                else if (root.ValueKind == JsonValueKind.Array)
                {
                    foreach (var item in root.EnumerateArray())
                    {
                        if (item.TryGetProperty("src", out var s) && item.TryGetProperty("tgt", out var t))
                        {
                            AddDialogue(s.GetString() ?? "", t.GetString() ?? "");
                            added++;
                        }
                        else if (item.TryGetProperty("en", out var en) && item.TryGetProperty("tr", out var tr))
                        {
                            AddDialogue(en.GetString() ?? "", tr.GetString() ?? "");
                            added++;
                        }
                    }
                }
            }
        }
        catch
        {
            // Parsing failure handled gracefully
        }

        return added;
    }

    public int LoadSrtFile(string filePath)
    {
        if (!File.Exists(filePath)) return 0;

        int added = 0;
        try
        {
            var lines = File.ReadAllLines(filePath);
            var dialogueBlocks = new List<string>();
            var currentBlock = new List<string>();

            foreach (var line in lines)
            {
                string trimmed = line.Trim();
                if (string.IsNullOrEmpty(trimmed))
                {
                    if (currentBlock.Count > 0)
                    {
                        dialogueBlocks.Add(string.Join(" ", currentBlock));
                        currentBlock.Clear();
                    }
                }
                else if (!int.TryParse(trimmed, out _) && !trimmed.Contains("-->"))
                {
                    // Clean HTML formatting tags e.g. <i>, <b>
                    string cleanLine = Regex.Replace(trimmed, "<.*?>", string.Empty).Trim();
                    if (!string.IsNullOrEmpty(cleanLine))
                    {
                        currentBlock.Add(cleanLine);
                    }
                }
            }

            if (currentBlock.Count > 0)
            {
                dialogueBlocks.Add(string.Join(" ", currentBlock));
            }

            // Note: SRT files contain single-language subtitle lines.
            // We register them in the database for instant phrase discovery.
            lock (_lock)
            {
                foreach (var block in dialogueBlocks)
                {
                    // Index as dialogue template
                    AddDialogue(block, block);
                    added++;
                }
            }
        }
        catch
        {
            // Handled
        }

        return added;
    }

    public int LoadDirectory(string folderPath)
    {
        if (!Directory.Exists(folderPath)) return 0;

        int totalAdded = 0;
        foreach (var file in Directory.GetFiles(folderPath, "*.json", SearchOption.AllDirectories))
        {
            totalAdded += LoadJsonPatchFile(file);
        }
        foreach (var file in Directory.GetFiles(folderPath, "*.srt", SearchOption.AllDirectories))
        {
            totalAdded += LoadSrtFile(file);
        }
        return totalAdded;
    }

    public static string NormalizeForSearch(string input)
    {
        if (string.IsNullOrWhiteSpace(input)) return string.Empty;
        string lower = input.ToLowerInvariant();
        return Regex.Replace(lower, @"[^\w\s]", "").Trim();
    }
}
