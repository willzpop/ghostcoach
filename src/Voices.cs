// Voice engines for spoken coaching and reminders:
//  * "classic": Windows desktop voices through System.Speech (SAPI 5), e.g. Microsoft Zira Desktop.
//  * "modern":  Windows OneCore voices through Windows.Media.SpeechSynthesis (the voices Windows' own apps use),
//               which usually adds more voices and languages, e.g. Microsoft George, Susan, Mark.
// Both speak to the default audio device. If the modern engine isn't available, the classic one is used.
using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Media;

namespace GhostCoach
{
    public interface IVoice : IDisposable
    {
        void Speak(string text, double volumePct, int rate);
    }

    public static class Voices
    {
        public const string Classic = "classic", Modern = "modern";
        public static readonly string[] Engines = { Classic, Modern };

        public static string EngineName(string e) { return e == Modern ? "Windows modern voices" : "Windows classic voices"; }

        /// Installed voice names for an engine (empty when the engine isn't available).
        public static List<string> List(string engine)
        {
            try { return engine == Modern ? ModernVoice.Names() : ClassicVoice.Names(); }
            catch { return new List<string>(); }
        }

        /// Selftest: both engines list voices, and the modern one turns text into a WAV (nothing is played). Returns failures.
        public static int SelfTest()
        {
            int fails = 0;
            var classic = List(Classic); var modern = List(Modern);
            Console.WriteLine("Voices: classic " + classic.Count + " (" + string.Join(", ", classic) + "), modern " + modern.Count + " (" + string.Join(", ", modern) + ")");
            if (classic.Count == 0) { Console.WriteLine("FAIL: no classic voices"); fails++; }
            if (modern.Count > 0)
            {
                try
                {
                    using (var v = new ModernVoice(modern.Last()))
                    {
                        v.SetOptions(70, 2);
                        var wav = v.Synthesize("Brake 12 metres later");
                        bool ok = wav.Length > 1000 && wav[0] == 'R' && wav[1] == 'I' && wav[2] == 'F' && wav[3] == 'F';
                        Console.WriteLine("Modern voice " + modern.Last() + ": " + wav.Length + " bytes of WAV");
                        if (!ok) { Console.WriteLine("FAIL: modern voice gave no WAV"); fails++; }
                    }
                }
                catch (Exception ex) { Console.WriteLine("FAIL: modern voice: " + ex.Message); fails++; }
            }
            if (!(Create("nonsense", "nobody") is ClassicVoice)) { Console.WriteLine("FAIL: unknown engine falls back to classic"); fails++; }
            return fails;
        }

        /// A voice for the engine and name picked in settings; falls back to the classic engine and its default voice.
        public static IVoice Create(string engine, string name)
        {
            if (engine == Modern) { try { return new ModernVoice(name); } catch { } }
            return new ClassicVoice(name);
        }
    }

    class ClassicVoice : IVoice
    {
        readonly System.Speech.Synthesis.SpeechSynthesizer _s = new System.Speech.Synthesis.SpeechSynthesizer();

        public static List<string> Names()
        {
            using (var s = new System.Speech.Synthesis.SpeechSynthesizer())
                return s.GetInstalledVoices().Where(v => v.Enabled).Select(v => v.VoiceInfo.Name).ToList();
        }

        public ClassicVoice(string name)
        {
            _s.SetOutputToDefaultAudioDevice();
            if (!string.IsNullOrEmpty(name)) { try { _s.SelectVoice(name); } catch { } }
        }

        public void Speak(string text, double volumePct, int rate)
        {
            _s.Rate = Math.Max(-10, Math.Min(10, rate));
            _s.Volume = (int)Math.Max(0, Math.Min(100, volumePct));
            _s.Speak(text);
        }

        public void Dispose() { _s.Dispose(); }
    }

    class ModernVoice : IVoice
    {
        readonly Windows.Media.SpeechSynthesis.SpeechSynthesizer _s = new Windows.Media.SpeechSynthesis.SpeechSynthesizer();

        public static List<string> Names()
        {
            return Windows.Media.SpeechSynthesis.SpeechSynthesizer.AllVoices.Select(v => v.DisplayName).ToList();
        }

        public ModernVoice(string name)
        {
            if (!string.IsNullOrEmpty(name))
            {
                var v = Windows.Media.SpeechSynthesis.SpeechSynthesizer.AllVoices.FirstOrDefault(x => x.DisplayName == name);
                if (v != null) _s.Voice = v;
            }
        }

        public void SetOptions(double volumePct, int rate)
        {
            // classic rate -10..10 mapped onto the modern speaking rate 0.5x..3x (classic 2 is about 1.2x)
            _s.Options.SpeakingRate = Math.Max(0.5, Math.Min(3.0, 1.0 + rate * 0.1));
            _s.Options.AudioVolume = Math.Max(0, Math.Min(1, volumePct / 100.0));
        }

        public void Speak(string text, double volumePct, int rate)
        {
            SetOptions(volumePct, rate);
            var wav = Synthesize(text);
            using (var ms = new MemoryStream(wav))
            using (var p = new SoundPlayer(ms)) p.PlaySync();   // the stream is a WAV file
        }

        /// The spoken text as WAV bytes (also used by the selftest, which doesn't play it).
        public byte[] Synthesize(string text)
        {
            var stream = Wait(_s.SynthesizeTextToStreamAsync(text));
            var wav = new byte[(int)stream.Size];
            using (var reader = new Windows.Storage.Streams.DataReader(stream.GetInputStreamAt(0)))
            {
                Wait(reader.LoadAsync((uint)wav.Length));
                reader.ReadBytes(wav);
            }
            stream.Dispose();
            return wav;
        }

        /// Runs on the audio thread, so simply wait for the WinRT operation to finish.
        static T Wait<T>(Windows.Foundation.IAsyncOperation<T> op)
        {
            var until = DateTime.UtcNow.AddSeconds(10);
            while (op.Status == Windows.Foundation.AsyncStatus.Started)
            {
                if (DateTime.UtcNow > until) { op.Cancel(); throw new TimeoutException("Voice took too long"); }
                System.Threading.Thread.Sleep(5);
            }
            if (op.Status != Windows.Foundation.AsyncStatus.Completed) throw new InvalidOperationException("Voice failed: " + op.Status);
            return op.GetResults();
        }

        public void Dispose() { _s.Dispose(); }
    }
}
