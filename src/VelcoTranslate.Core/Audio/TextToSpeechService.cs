using Windows.Media.SpeechSynthesis;
using Windows.Media.Playback;
using Windows.Media.Core;

namespace VelcoTranslate.Core.Audio;

public class TextToSpeechService : IDisposable
{
    private readonly SpeechSynthesizer _synthesizer = new();
    private readonly MediaPlayer _player = new();
    private bool _isEnabled;
    private readonly object _lock = new();

    public bool IsEnabled
    {
        get => _isEnabled;
        set => _isEnabled = value;
    }

    public double Volume
    {
        get => _player.Volume;
        set => _player.Volume = Math.Clamp(value, 0.0, 1.0);
    }

    public TextToSpeechService()
    {
        SelectTurkishVoice();
    }

    private void SelectTurkishVoice()
    {
        try
        {
            var turkishVoice = SpeechSynthesizer.AllVoices
                .FirstOrDefault(v => v.Language.StartsWith("tr", StringComparison.OrdinalIgnoreCase));

            if (turkishVoice != null)
            {
                _synthesizer.Voice = turkishVoice;
            }
        }
        catch
        {
            // Use default system voice
        }
    }

    public async Task SpeakAsync(string text, CancellationToken ct = default)
    {
        if (!_isEnabled || string.IsNullOrWhiteSpace(text)) return;

        try
        {
            SpeechSynthesisStream stream = await _synthesizer.SynthesizeTextToStreamAsync(text).AsTask(ct);
            var source = MediaSource.CreateFromStream(stream, stream.ContentType);

            lock (_lock)
            {
                _player.Source = source;
                _player.Play();
            }
        }
        catch
        {
            // Speech playback non-critical
        }
    }

    public void Stop()
    {
        lock (_lock)
        {
            try
            {
                _player.Pause();
                _player.Source = null;
            }
            catch
            {
                // Ignored
            }
        }
    }

    public void Dispose()
    {
        Stop();
        _synthesizer.Dispose();
        _player.Dispose();
    }
}
