namespace VelcoTranslate.Core.Text;

/// <summary>
/// Scores readability of OCR-recognized subtitle text and rejects garbled OCR artifacts
/// (e.g. "ancigish abot me2" over bright backgrounds) before they reach translation or overlay.
/// </summary>
public static class OcrQualityScorer
{
    public const double DefaultGibberishThreshold = 0.50;
    public const double HighConfidenceThreshold = 0.72;

    private static readonly HashSet<string> CommonEnglishWords = new(StringComparer.OrdinalIgnoreCase)
    {
        "a", "i", "am", "an", "as", "at", "be", "by", "do", "go", "he", "hi", "if", "in", "is", "it",
        "me", "my", "no", "of", "oh", "ok", "on", "or", "pm", "so", "to", "up", "us", "we",
        "hmm", "shh", "shhh", "mr", "ms", "mrs", "dr", "jr", "sr", "st", "vs", "tv",
        "all", "and", "any", "are", "ask", "bad", "big", "boy", "but", "can", "cut", "day", "did",
        "die", "end", "far", "few", "for", "get", "god", "got", "gun", "guy", "had", "has", "her",
        "hey", "him", "his", "hit", "hot", "how", "its", "job", "kid", "let", "lie", "lot", "low",
        "mad", "man", "may", "men", "met", "new", "not", "now", "off", "old", "one", "our", "out",
        "own", "pay", "put", "ran", "red", "run", "sad", "saw", "say", "see", "set", "she", "sir",
        "sit", "six", "son", "ten", "the", "too", "top", "try", "two", "use", "war", "was", "way",
        "who", "why", "win", "won", "yes", "yet", "you",
        "able", "also", "away", "back", "been", "best", "body", "both", "call", "came", "care",
        "case", "city", "come", "dead", "deal", "does", "done", "door", "down", "each", "easy",
        "else", "even", "ever", "eyes", "face", "fact", "fall", "fast", "fear", "feel", "felt",
        "find", "fine", "fire", "five", "food", "four", "free", "from", "full", "game", "gave",
        "girl", "give", "glad", "goes", "gone", "good", "grab", "grow", "guys", "half", "hand",
        "hang", "hard", "hate", "have", "head", "hear", "hell", "help", "here", "high", "hold",
        "home", "hope", "hour", "hurt", "idea", "into", "just", "keep", "kept", "kill", "kind",
        "king", "knew", "know", "land", "last", "late", "lead", "left", "less", "life", "like",
        "line", "live", "long", "look", "lord", "lose", "lost", "love", "made", "make", "many",
        "mean", "meet", "mind", "mine", "miss", "more", "most", "move", "much", "must", "name",
        "near", "need", "next", "nice", "none", "okay", "once", "only", "open", "over", "pain",
        "part", "pass", "past", "pick", "plan", "play", "pull", "push", "quit", "rain", "read",
        "real", "rest", "rich", "ride", "ring", "road", "rock", "room", "rule", "safe", "said",
        "same", "save", "seem", "seen", "self", "send", "sent", "ship", "shit", "shot", "show",
        "shut", "sick", "side", "sign", "soon", "sort", "soul", "spot", "star", "stay", "step",
        "stop", "such", "sure", "take", "talk", "team", "tell", "than", "that", "them", "then",
        "they", "this", "time", "told", "took", "town", "tree", "true", "turn", "type", "upon",
        "used", "very", "wait", "wake", "walk", "wall", "want", "warm", "warn", "wash", "weak",
        "wear", "week", "well", "went", "were", "west", "what", "when", "whom", "wide", "wife",
        "wild", "will", "wind", "wine", "wish", "with", "word", "wore", "work", "yeah", "year",
        "your", "zero",
        "about", "after", "again", "alive", "alone", "along", "always", "angry", "another",
        "around", "asked", "avoid", "awake", "beast", "because", "before", "began", "begin",
        "behind", "being", "believe", "below", "better", "between", "beyond", "black", "blade",
        "bleed", "blind", "blood", "bottle", "bound", "break", "bring", "broke", "brother",
        "build", "built", "burn", "cannot", "carry", "catch", "caught", "cause", "chance",
        "change", "check", "child", "choice", "choose", "clear", "climb", "close", "comes",
        "coming", "could", "count", "course", "cover", "crazy", "cross", "crowd", "curse",
        "dance", "danger", "dark", "daughter", "death", "decide", "deep", "demon", "destroy",
        "didn't", "doing", "don't", "doubt", "dragon", "dream", "drink", "drive", "drop",
        "dying", "earth", "either", "elder", "empty", "enemy", "enough", "enter", "escape",
        "every", "everyone", "everything", "evil", "exact", "exist", "extra", "faith", "false",
        "family", "father", "fault", "field", "fight", "final", "finds", "finish", "first",
        "flame", "flesh", "floor", "follow", "force", "forest", "forget", "forgive", "found",
        "friend", "friends", "front", "funny", "future", "gates", "ghost", "giant", "given",
        "gives", "glass", "glory", "going", "golden", "gonna", "gotta", "grace", "grand",
        "grave", "great", "green", "ground", "group", "guard", "guess", "guilt", "happy",
        "haven't", "having", "heard", "heart", "heavy", "hello", "hence", "hero", "hidden",
        "honey", "honor", "horse", "house", "human", "hurry", "i'll", "i'm", "i've", "isn't",
        "it's", "inside", "instead", "island", "itself", "join", "journey", "judge", "keeps",
        "killed", "killer", "kingdom", "knife", "knight", "known", "knows", "large", "later",
        "laugh", "learn", "least", "leave", "leaving", "let's", "level", "light", "likely",
        "listen", "little", "lived", "lives", "living", "local", "locked", "longer", "looked",
        "looking", "looks", "loose", "losing", "loved", "loves", "lucky", "lying", "machine",
        "magic", "major", "makes", "making", "master", "matter", "maybe", "means", "meant",
        "memory", "mercy", "metal", "might", "million", "minute", "mirror", "mission", "mistake",
        "moment", "money", "monster", "month", "morning", "mother", "mountain", "mouth", "moved",
        "moving", "murder", "music", "myself", "named", "nature", "nearly", "needs", "neither",
        "never", "night", "noble", "noise", "north", "nothing", "notice", "number", "ocean",
        "offer", "often", "older", "opened", "order", "other", "others", "ought", "outside",
        "owner", "palace", "panic", "paper", "party", "passed", "path", "peace", "people",
        "perfect", "perhaps", "person", "phone", "piece", "place", "plain", "planet", "player",
        "please", "plenty", "point", "poison", "police", "portal", "possible", "power", "pray",
        "pretty", "price", "pride", "prince", "prison", "private", "probably", "problem",
        "promise", "protect", "proud", "prove", "public", "queen", "quest", "quick", "quiet",
        "quite", "radio", "raise", "range", "rather", "reach", "ready", "really", "reason",
        "recall", "receive", "record", "remain", "remember", "remove", "repair", "repeat",
        "reply", "report", "rescue", "resist", "respect", "return", "revenge", "reward",
        "right", "river", "rough", "round", "route", "royal", "ruins", "rules", "running",
        "sacred", "safety", "saint", "salty", "samurai", "saved", "saying", "scared", "scene",
        "school", "scream", "search", "season", "second", "secret", "secure", "seeing", "seems",
        "seize", "sense", "serve", "service", "settle", "seven", "several", "shadow", "shake",
        "shall", "shame", "shape", "share", "sharp", "she's", "shield", "shine", "shock",
        "shoot", "short", "should", "shout", "shown", "shows", "sight", "signal", "silence",
        "silent", "silver", "simple", "simply", "since", "single", "sister", "sitting", "skill",
        "skull", "slave", "sleep", "slowly", "small", "smart", "smell", "smile", "smoke",
        "snake", "solid", "solve", "somebody", "someone", "something", "sometimes", "somewhere",
        "sorry", "sound", "south", "space", "spare", "speak", "special", "speech", "speed",
        "spell", "spend", "spent", "spirit", "split", "spoke", "squad", "squid", "stage",
        "stand", "start", "state", "station", "statue", "steal", "steel", "stick", "still",
        "stolen", "stone", "stood", "store", "storm", "story", "strange", "street", "strength",
        "strike", "strong", "struck", "stuck", "study", "stuff", "stupid", "style", "sudden",
        "suffer", "sugar", "summer", "supply", "support", "suppose", "surface", "surprise",
        "survive", "suspect", "swear", "sweet", "swift", "sword", "symbol", "system", "table",
        "taken", "takes", "taking", "talent", "talked", "talking", "target", "taste", "taught",
        "teach", "tears", "telling", "temple", "terrible", "terror", "thank", "thanks", "that's",
        "their", "theirs", "there", "there's", "these", "they're", "thick", "thief", "thing",
        "things", "think", "thinking", "third", "those", "though", "thought", "thousand",
        "threat", "three", "threw", "throat", "throne", "through", "throw", "thrown", "tight",
        "times", "tired", "title", "today", "together", "tomorrow", "tonight", "tooth", "torch",
        "total", "touch", "tough", "toward", "towards", "tower", "track", "trade", "trail",
        "train", "traitor", "trapped", "travel", "treasure", "treat", "trial", "tribe", "trick",
        "tried", "troop", "trouble", "truck", "truly", "trust", "truth", "trying", "tunnel",
        "turned", "turning", "twelve", "twenty", "twice", "uncle", "under", "understand", "union",
        "unique", "unit", "unite", "united", "unless", "unlike", "until", "unusual", "upper",
        "upset", "urgent", "useful", "useless", "usual", "valley", "value", "vanish", "vessel",
        "victim", "victory", "video", "village", "villain", "vision", "visit", "voice", "void",
        "wait", "waited", "waiting", "waking", "walked", "walking", "wanted", "wants", "warning",
        "warrior", "wasn't", "waste", "watch", "watching", "water", "waves", "we'll", "we're",
        "we've", "wealth", "weapon", "weapons", "weather", "wedding", "weight", "welcome",
        "weren't", "western", "what's", "whatever", "wheel", "where", "where's", "whether",
        "which", "while", "whisper", "white", "who's", "whoever", "whole", "whose", "wicked",
        "widow", "wilds", "willing", "window", "wings", "winner", "winter", "wisdom", "witch",
        "witcher", "within", "without", "witness", "wizard", "woman", "women", "won't", "wonder",
        "wooden", "woods", "words", "worked", "working", "works", "world", "worried", "worry",
        "worse", "worst", "worth", "would", "wouldn't", "wound", "wrath", "wreck", "write",
        "written", "wrong", "wrote", "years", "yellow", "yesterday", "you'd", "you'll", "you're",
        "you've", "young", "yours", "yourself", "youth", "zombie"
    };

    private static readonly char[] TrimPunctuation = { '.', ',', '!', '?', ';', ':', '"', '\'', '(', ')', '[', ']', '-', '—', '…', '«', '»' };
    private static readonly char[] GarbageSymbols = { '@', '#', '$', '%', '^', '*', '~', '|', '\\', '_', '=', '<', '>', '{', '}' };

    public static double ScoreReadability(string? text)
    {
        if (string.IsNullOrWhiteSpace(text)) return 0.0;

        string trimmed = text.Trim();
        if (trimmed.Length < 2) return 0.0;

        var rawTokens = trimmed.Split((char[]?)null, StringSplitOptions.RemoveEmptyEntries);
        if (rawTokens.Length == 0) return 0.0;

        double totalTokenScore = 0.0;
        int validTokens = 0;
        int commonWordMatches = 0;
        int midWordDigitCount = 0;
        int garbageSymbolCount = 0;
        int straySingleCharCount = 0;
        int garbledFragmentCount = 0;

        foreach (var rawToken in rawTokens)
        {
            if (rawToken.IndexOfAny(GarbageSymbols) >= 0)
            {
                garbageSymbolCount++;
            }

            string token = rawToken.Trim(TrimPunctuation);
            if (token.Length == 0) continue;

            validTokens++;
            double tokenScore = 0.50;
            bool hasBrokenDashFragment = HasBrokenDashFragment(rawToken);
            bool hasStrayColonFragment = rawToken.EndsWith(':') && token.Length <= 2 &&
                                         !CommonEnglishWords.Contains(token) && !token.All(char.IsUpper);
            bool hasMidWordColon = HasMidWordColon(token);
            bool hasCorruptedUpperCase = HasCorruptedUpperCaseInterior(token);
            bool hasTripleConsonant = HasTripleIdenticalConsonant(token);
            bool hasGluedApostrophe = HasGluedApostropheWord(token);

            bool hasLetter = false;
            bool hasDigit = false;
            int vowels = 0;
            int maxConsecutiveConsonants = 0;
            int currentConsonants = 0;

            for (int i = 0; i < token.Length; i++)
            {
                char c = token[i];
                if (char.IsLetter(c))
                {
                    hasLetter = true;
                    if (IsVowel(c))
                    {
                        vowels++;
                        currentConsonants = 0;
                    }
                    else
                    {
                        currentConsonants++;
                        if (currentConsonants > maxConsecutiveConsonants)
                            maxConsecutiveConsonants = currentConsonants;
                    }
                }
                else if (char.IsDigit(c))
                {
                    hasDigit = true;
                    currentConsonants = 0;
                }
            }

            // Heavy penalty for mixed letters+digits inside a word (classic OCR noise like "me2", "ab0t")
            if (hasLetter && hasDigit && !IsValidAlphanumericOrdinal(token))
            {
                midWordDigitCount++;
                tokenScore -= 0.45;
            }
            else if (!hasLetter && hasDigit)
            {
                // Pure number token (e.g. "2077", "100") is neutral-positive
                tokenScore = 0.65;
            }
            else if (hasLetter)
            {
                // Check common English word dictionary (including contractions like "wind's" -> "wind")
                string baseToken = token;
                int apostropheIdx = token.IndexOf('\'');
                if (apostropheIdx > 0)
                {
                    baseToken = token[..apostropheIdx];
                }

                if (CommonEnglishWords.Contains(token) || CommonEnglishWords.Contains(baseToken))
                {
                    commonWordMatches++;
                    tokenScore = 1.0;
                }
                else if (token.Length == 1)
                {
                    // Single letters other than 'a'/'I' are usually OCR fragments
                    straySingleCharCount++;
                    tokenScore = 0.15;
                }
                else
                {
                    int letterCount = 0;
                    for (int cIdx = 0; cIdx < token.Length; cIdx++)
                    {
                        if (char.IsLetter(token[cIdx])) letterCount++;
                    }

                    double vowelRatio = letterCount > 0 ? (double)vowels / letterCount : 0.0;
                    if (vowels == 0 && token.Length >= 3)
                    {
                        // Vowel-less word >= 3 chars (unless short acronym like "Mr", "Dr", "FBI")
                        bool isShortAcronym = token.Length <= 3 && token.All(char.IsUpper);
                        tokenScore = isShortAcronym ? 0.60 : 0.15;
                    }
                    else if (vowels == 0 && letterCount == 2 && !token.All(char.IsUpper))
                    {
                        // 2-letter vowel-less non-dictionary fragment (e.g. "tr", "vc")
                        garbledFragmentCount++;
                        tokenScore = 0.15;
                    }
                    else if (vowelRatio >= 0.20 && vowelRatio <= 0.70)
                    {
                        tokenScore = 0.62;
                    }
                    else
                    {
                        tokenScore = 0.30;
                    }

                    if (maxConsecutiveConsonants >= 5)
                    {
                        tokenScore -= 0.25;
                    }
                }
            }

            if (hasBrokenDashFragment)
            {
                garbledFragmentCount++;
                tokenScore -= 0.35;
            }
            else if (hasStrayColonFragment)
            {
                garbledFragmentCount++;
                tokenScore -= 0.25;
            }

            if (hasMidWordColon)
            {
                garbledFragmentCount++;
                tokenScore -= 0.50;
            }
            if (hasCorruptedUpperCase)
            {
                garbledFragmentCount++;
                tokenScore -= 0.50;
            }
            if (hasTripleConsonant)
            {
                garbledFragmentCount++;
                tokenScore -= 0.45;
            }
            if (hasGluedApostrophe)
            {
                garbledFragmentCount++;
                tokenScore -= 0.40;
            }

            totalTokenScore += Math.Clamp(tokenScore, 0.0, 1.0);
        }

        if (validTokens == 0) return 0.0;

        double avgScore = totalTokenScore / validTokens;

        // Multi-word sentence with zero recognized common words and any OCR defect is very likely gibberish
        if (validTokens >= 3 && commonWordMatches == 0)
        {
            avgScore -= 0.18;
        }
        else if (commonWordMatches > 0)
        {
            double commonRatio = (double)commonWordMatches / validTokens;
            avgScore += Math.Min(0.18, commonRatio * 0.22);
        }

        // Extra penalties for OCR garbage indicators
        avgScore -= midWordDigitCount * 0.18;
        avgScore -= garbageSymbolCount * 0.15;
        if (garbledFragmentCount >= 2)
        {
            avgScore -= Math.Min(0.35, garbledFragmentCount * 0.08);
        }
        if (straySingleCharCount >= 2)
        {
            avgScore -= 0.15;
        }

        // Small reward for proper sentence-ending punctuation
        char last = trimmed[^1];
        if (last == '.' || last == '!' || last == '?' || last == '"' || last == '…')
        {
            avgScore += 0.04;
        }

        return Math.Clamp(avgScore, 0.0, 1.0);
    }

    public static bool IsGibberish(string? text, double threshold = DefaultGibberishThreshold)
    {
        if (string.IsNullOrWhiteSpace(text)) return true;

        string trimmed = text.Trim();
        var rawTokens = trimmed.Split((char[]?)null, StringSplitOptions.RemoveEmptyEntries);

        int vowelLessTokenCount = 0;
        int straySingleCharCount = 0;
        int corruptedTokenCount = 0;
        int validWordTokens = 0;

        foreach (var rawToken in rawTokens)
        {
            string token = rawToken.Trim(TrimPunctuation);
            if (token.Length == 0) continue;

            validWordTokens++;

            if (HasMidWordColon(token) ||
                HasCorruptedUpperCaseInterior(token) ||
                HasTripleIdenticalConsonant(token) ||
                HasGluedApostropheWord(token))
            {
                corruptedTokenCount++;
            }

            int letterCount = 0;
            int vowels = 0;
            for (int i = 0; i < token.Length; i++)
            {
                char c = token[i];
                if (char.IsLetter(c))
                {
                    letterCount++;
                    if (IsVowel(c)) vowels++;
                }
            }

            // Vowel-less word >= 3 chars, unless short all-caps acronym ("FBI", "Dr") or common short word ("mr", "dr", "hmm"...).
            if (letterCount >= 3 && vowels == 0)
            {
                bool isShortAcronym = token.Length <= 3 && token.All(char.IsUpper);
                bool isCommonShort = CommonEnglishWords.Contains(token);
                if (!isShortAcronym && !isCommonShort)
                {
                    vowelLessTokenCount++;
                }
            }

            // Stray single characters, exempting "a" and "I" (case-insensitive).
            if (token.Length == 1 && letterCount == 1)
            {
                string lower = token.ToLowerInvariant();
                if (lower != "a" && lower != "i")
                {
                    straySingleCharCount++;
                }
            }
        }

        // Hard fail #2: Stray single characters dominate the text (e.g. "x y z q", "a b c").
        // In multi-word sentences where real words exist, stray chars are penalized in ScoreReadability.
        if (straySingleCharCount >= 2 && (validWordTokens <= 3 || (double)straySingleCharCount / validWordTokens >= 0.40))
        {
            return true;
        }

        // Multi-word sentences: reject only when vowel-less token ratio >= 0.35.
        // Short (1-2 word) texts: reject if any vowel-less invalid token exists.
        if (validWordTokens >= 3)
        {
            if ((double)vowelLessTokenCount / validWordTokens >= 0.35) return true;
        }
        else if (validWordTokens > 0 && vowelLessTokenCount > 0)
        {
            return true;
        }

        // Hard fail #3: Retro OCR corruption dominates the line (mid-word colons, corrupted ALL-CAPS, triple consonants, glued apostrophes).
        // Short (1-2 word) texts: reject if any corrupted token exists (e.g. "MISSION OBüECTIVE").
        if (validWordTokens >= 3)
        {
            if (corruptedTokenCount >= 2 && (double)corruptedTokenCount / validWordTokens >= 0.50)
            {
                return true;
            }
        }
        else if (validWordTokens > 0 && corruptedTokenCount > 0)
        {
            return true;
        }

        return ScoreReadability(text) < threshold;
    }

    internal static bool HasMidWordColon(string token)
    {
        for (int i = 1; i < token.Length - 1; i++)
        {
            if (token[i] == ':' && (char.IsLetter(token[i - 1]) || char.IsLetter(token[i + 1])))
                return true;
        }
        return false;
    }

    internal static bool HasCorruptedUpperCaseInterior(string token)
    {
        if (token.Length < 4) return false;
        int upperCount = 0;
        bool hasInteriorLower = false;
        for (int i = 0; i < token.Length; i++)
        {
            if (char.IsUpper(token[i])) upperCount++;
            if (i > 0 && i < token.Length - 1 &&
                char.IsUpper(token[i - 1]) && char.IsLower(token[i]) && char.IsUpper(token[i + 1]))
            {
                hasInteriorLower = true;
            }
        }
        return upperCount >= 3 && hasInteriorLower;
    }

    internal static bool HasTripleIdenticalConsonant(string token)
    {
        if (token.Length < 4 || CommonEnglishWords.Contains(token)) return false;
        int run = 1;
        char prev = '\0';
        for (int i = 0; i < token.Length; i++)
        {
            char c = char.ToLowerInvariant(token[i]);
            if (char.IsLetter(c) && !IsVowel(c) && c == prev)
            {
                run++;
                if (run >= 3) return true;
            }
            else
            {
                prev = c;
                run = 1;
            }
        }
        return false;
    }

    internal static bool HasGluedApostropheWord(string token)
    {
        if (CommonEnglishWords.Contains(token)) return false;
        int idx = token.IndexOf('\'');
        return idx >= 3 && idx + 1 < token.Length && char.IsLower(token[idx - 1]) && char.IsUpper(token[idx + 1]);
    }

    private static bool IsVowel(char c) => c is
        'a' or 'e' or 'i' or 'o' or 'u' or 'y' or
        'A' or 'E' or 'I' or 'O' or 'U' or 'Y' or
        'ö' or 'ü' or 'ı' or 'İ' or 'Ö' or 'Ü';

    private static bool HasBrokenDashFragment(string rawToken)
    {
        if (rawToken.IndexOf('—') < 0 && rawToken.IndexOf('-') < 0)
            return false;

        int dashCount = 0;
        bool hasEmDash = false;
        bool hasLetter = false;
        for (int i = 0; i < rawToken.Length; i++)
        {
            char c = rawToken[i];
            if (c == '—') { hasEmDash = true; dashCount++; }
            else if (c == '-') { dashCount++; }
            else if (char.IsLetter(c)) { hasLetter = true; }
        }

        if (!hasLetter || !hasEmDash) return false;

        var parts = rawToken.Split(new[] { '—', '-' }, StringSplitOptions.RemoveEmptyEntries);
        if (parts.Length == 0) return false;
        if (dashCount >= 2) return true;

        foreach (var part in parts)
        {
            string cleanPart = part.Trim(TrimPunctuation);
            if (cleanPart.Length == 0) continue;
            if (cleanPart.Length <= 2 && !CommonEnglishWords.Contains(cleanPart))
                return true;
            if (cleanPart.Length >= 3 && !cleanPart.Any(IsVowel) &&
                !CommonEnglishWords.Contains(cleanPart) && !cleanPart.All(char.IsUpper))
                return true;
        }

        return false;
    }

    private static bool IsValidAlphanumericOrdinal(string token)
    {
        if (token.Length < 3 || token.Length > 5) return false;
        string lower = token.ToLowerInvariant();
        if (lower.EndsWith("st") || lower.EndsWith("nd") || lower.EndsWith("rd") || lower.EndsWith("th"))
        {
            return lower[..^2].All(char.IsDigit);
        }
        return false;
    }
}
