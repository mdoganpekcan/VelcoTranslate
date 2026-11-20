using System.Diagnostics;
using System.Text.RegularExpressions;
using VelcoTranslate.Core.Models;

namespace VelcoTranslate.Core.Translation;

/// <summary>
/// Ultra-fast local offline translation provider (< 0.5 ms latency, 0 network dependencies).
/// Contains high-frequency gaming dialogues, quest verbs, UI prompts, and conversational patterns.
/// </summary>
public class LocalDictionaryTranslationProvider : ITranslationProvider
{
    public string Name => "Yerel Çevrimdışı Sözlük (0.1 ms Offline)";

    private readonly Dictionary<string, string> _exactDictionary = new(StringComparer.OrdinalIgnoreCase)
    {
        // Common UI & System
        ["Quest Complete"] = "Görev Tamamlandı",
        ["Quest Completed"] = "Görev Tamamlandı",
        ["Quest Failed"] = "Görev Başarısız",
        ["New Quest"] = "Yeni Görev",
        ["Objective Updated"] = "Hedef Güncellendi",
        ["Level Up"] = "Seviye Atlandı!",
        ["Game Saved"] = "Oyun Kaydedildi",
        ["Auto Saving..."] = "Otomatik Kaydediliyor...",
        ["Inventory Full"] = "Envanter Dolu",
        ["Fast Travel Unavailable"] = "Hızlı Seyahat Kullanılamaz",
        ["You are encumbered"] = "Aşırı yük taşıyorsunuz",
        ["Press E to interact"] = "Etkileşime geçmek için [E] tuşuna basın",
        ["Press F to pay respects"] = "Saygı duruşu için [F] tuşuna basın",
        ["Press Space to jump"] = "Zıplamak için [Boşluk] tuşuna basın",
        ["Hold Shift to sprint"] = "Koşmak için [Shift] basılı tutun",
        ["Reload"] = "Yeniden Doldur",
        ["Out of Ammo"] = "Mermi Bitti",
        ["Health Low"] = "Can Düşük",
        ["Critical Hit"] = "Kritik Vuruş",
        ["Mission Complete"] = "Görev Başarılı",
        ["Mission Failed"] = "Görev Başarısız",

        // Common Gaming Dialogue & RPG Conversations
        ["Yes"] = "Evet",
        ["No"] = "Hayır",
        ["Of course"] = "Elbette",
        ["I understand"] = "Anladım",
        ["What do you want?"] = "Ne istiyorsun?",
        ["What happened here?"] = "Burada ne oldu?",
        ["Who are you?"] = "Sen kimsin?",
        ["Where are we going?"] = "Nereye gidiyoruz?",
        ["Follow me"] = "Beni takip et",
        ["Stay here"] = "Burada kal",
        ["Watch out!"] = "Dikkat et!",
        ["Get down!"] = "Yere yat!",
        ["Take cover!"] = "Siper al!",
        ["Help me!"] = "Bana yardım et!",
        ["Thank you"] = "Teşekkür ederim",
        ["Good luck"] = "İyi şanslar",
        ["Goodbye"] = "Hoşça kal",
        ["See you later"] = "Sonra görüşürüz",
        ["Let's go"] = "Hadi gidelim",
        ["Come on"] = "Hadi",
        ["Wait for me"] = "Beni bekle",
        ["I have a bad feeling about this"] = "Bu konuda içimde kötü bir his var",
        ["It's quiet... too quiet"] = "Burası sessiz... fazla sessiz",
        ["There's nothing here"] = "Burada hiçbir şey yok",
        ["We need to move"] = "Harekete geçmemiz gerek",
        ["Are you ready?"] = "Hazır mısın?",
        ["I'm ready"] = "Hazırım",
        ["Not yet"] = "Henüz değil",
        ["Leave me alone"] = "Beni yalnız bırak",
        ["Don't move"] = "Kıpırdama",
        ["Drop your weapon"] = "Silahını bırak",
        ["I will kill you"] = "Seni öldüreceğim",
        ["You cannot defeat me"] = "Beni yenemezsin",
        ["Is anyone there?"] = "Orada kimse var mı?",
        ["What was that noise?"] = "O ses de neydi?",
        ["Must have been the wind"] = "Rüzgar olmalı",
        ["Enemy spotted"] = "Düşman görüldü",
        ["Target eliminated"] = "Hedef etkisiz hale getirildi",
        ["Area clear"] = "Bölge temiz",
        ["We are under attack"] = "Saldırı altındayız!",
        ["Fall back!"] = "Geri çekilin!",
        ["Hold the line!"] = "Hattı koruyun!",
        ["Open the door"] = "Kapıyı aç",
        ["The door is locked"] = "Kapı kilitli",
        ["I need a key"] = "Bir anahtara ihtiyacım var",
        ["Find another way"] = "Başka bir yol bul",
        ["Look over there"] = "Şuraya bak",
        ["What is that?"] = "O da ne?",
        ["I don't believe it"] = "Buna inanamıyorum",
        ["It can't be"] = "Bu olamaz",
        ["Tell me more"] = "Bana daha fazlasını anlat",
        ["I have work to do"] = "Yapacak işlerim var",
        ["Farewell"] = "Elveda",
        ["Take this"] = "Bunu al",
        ["Here you go"] = "İşte, al",
        ["How much?"] = "Ne kadar?",
        ["Deal"] = "Anlaştık",
        ["Never mind"] = "Boş ver",
        ["As you wish"] = "Nasıl istersen",
        ["Interesting..."] = "İlginç...",
        ["Understood"] = "Anlaşıldı"
    };

    public Task<TranslationResult> TranslateAsync(string text, string sourceLanguage, string targetLanguage, CancellationToken ct = default)
    {
        var sw = Stopwatch.StartNew();
        string clean = text.Trim();

        // 1. Direct exact lookup
        if (_exactDictionary.TryGetValue(clean, out string? exact))
        {
            sw.Stop();
            return Task.FromResult(new TranslationResult(clean, exact, Name, sw.ElapsedMilliseconds, false, true));
        }

        // 2. Case-insensitive normalization without trailing punctuation
        string trimmedPunct = clean.TrimEnd('.', '!', '?', ',', '…');
        if (_exactDictionary.TryGetValue(trimmedPunct, out string? punctMatch))
        {
            char lastChar = clean[^1];
            string punctuation = (lastChar == '!' || lastChar == '?' || lastChar == '.') ? lastChar.ToString() : "";
            sw.Stop();
            return Task.FromResult(new TranslationResult(clean, punctMatch + punctuation, Name, sw.ElapsedMilliseconds, false, true));
        }

        // 3. Fallback: Cannot translate complex paragraph completely offline
        sw.Stop();
        return Task.FromResult(TranslationResult.Failed(clean, Name, "Sözlükte bulunamadı (Çevrimiçi sağlayıcıya aktarılıyor)", sw.ElapsedMilliseconds));
    }

    public void AddCustomWord(string english, string turkish)
    {
        if (!string.IsNullOrWhiteSpace(english) && !string.IsNullOrWhiteSpace(turkish))
        {
            _exactDictionary[english.Trim()] = turkish.Trim();
        }
    }
}
