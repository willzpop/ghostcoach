// Optional audio coaching: countdown beeps into brake points, and short spoken corner feedback.
using System;
using System.Collections.Concurrent;
using System.IO;
using System.Media;
using System.Threading;

namespace GhostCoach
{
    public class AudioCoach : IDisposable
    {
        readonly Config _cfg;
        readonly byte[] _tick, _go, _thr;

        /// Joins mono 16-bit WAVs made by Tone into one.
        static byte[] Concat(params byte[][] wavs)
        {
            var data = new MemoryStream();
            foreach (var w in wavs) data.Write(w, 44, w.Length - 44);
            int n = (int)data.Length;
            var ms = new MemoryStream();
            var bw = new BinaryWriter(ms);
            bw.Write(wavs[0], 0, 40); bw.Write(n); bw.Write(data.ToArray());
            bw.Flush();
            var o = ms.ToArray();
            BitConverter.GetBytes(36 + n).CopyTo(o, 4);
            return o;
        }
        readonly BlockingCollection<Action> _q = new BlockingCollection<Action>(16);
        readonly Thread _thread;
        IVoice _tts;
        DateTime _lastSpoken = DateTime.MinValue;

        public AudioCoach(Config cfg)
        {
            _cfg = cfg;
            _tick = Tone(880, 0.07);
            _go = Tone(1320, 0.16);
            // throttle: two quick high blips, clearly different from the brake tones
            var hi = Tone(1980, 0.06);
            var gap = Tone(1, 0.035);
            _thr = Concat(hi, gap, hi);
            _thread = new Thread(() => { foreach (var a in _q.GetConsumingEnumerable()) { try { a(); } catch { } } })
            { IsBackground = true, Name = "audio" };
            _thread.Start();
        }

        public void Attach(Coach coach) { Attach(coach, () => true); }

        /// enabled: whether audio coaching runs in the current session type.
        public void Attach(Coach coach, Func<bool> enabled)
        {
            coach.BrakeCue += stage => { if (_cfg.AudioBeeps && enabled()) Enqueue(() => Play(stage == 1 ? _go : _tick)); };
            coach.ThrottleCue += () => { if (_cfg.AudioThrottleBeep && enabled()) Enqueue(() => Play(_thr)); };
            coach.SpokenFeedback += text =>
            {
                if (!_cfg.AudioVoice || !enabled()) return;
                if ((DateTime.Now - _lastSpoken).TotalSeconds < 2.5) return;   // don't talk over itself
                _lastSpoken = DateTime.Now;
                Enqueue(() => Say(text));
            };
        }

        /// Reminders (pit limiter etc.) are spoken whenever "Speak reminders" is on, in any session type where reminders run.
        public void SayReminder(string text)
        {
            if (!_cfg.AudioReminders) return;
            Enqueue(() => { Play(_tick); Say(text); });
        }

        public void Test() { Enqueue(() => { Play(_tick); Thread.Sleep(420); Play(_tick); Thread.Sleep(420); Play(_go); Thread.Sleep(900); Play(_thr); Thread.Sleep(300); Say("Turn 3, brake 12 metres later"); }); }

        void Enqueue(Action a) { _q.TryAdd(a); }   // drop if the queue is full rather than lag behind

        void Play(byte[] wav)
        {
            using (var ms = new MemoryStream(wav))
            using (var p = new SoundPlayer(ms)) p.PlaySync();
        }

        void Say(string text)
        {
            // re-create the voice when the engine or voice is changed in settings
            string want = (_cfg.VoiceEngine ?? "") + "|" + (_cfg.VoiceName ?? "");
            if (_tts == null || want != _ttsKey)
            {
                if (_tts != null) _tts.Dispose();
                _tts = Voices.Create(_cfg.VoiceEngine, _cfg.VoiceName);
                _ttsKey = want;
            }
            _tts.Speak(text, _cfg.AudioVolume, _cfg.VoiceRate);
        }
        string _ttsKey;

        /// Says one line with the voice picked in settings (the "Test voice" button).
        public void TestVoice() { Enqueue(() => Say("Turn 3, brake 12 metres later")); }

        byte[] Tone(double hz, double seconds)
        {
            int rate = 44100, n = (int)(rate * seconds);
            var ms = new MemoryStream();
            var w = new BinaryWriter(ms);
            w.Write(new[] { 'R', 'I', 'F', 'F' }); w.Write(36 + n * 2); w.Write(new[] { 'W', 'A', 'V', 'E' });
            w.Write(new[] { 'f', 'm', 't', ' ' }); w.Write(16); w.Write((short)1); w.Write((short)1);
            w.Write(rate); w.Write(rate * 2); w.Write((short)2); w.Write((short)16);
            w.Write(new[] { 'd', 'a', 't', 'a' }); w.Write(n * 2);
            double vol = 0.45 * Math.Max(0, Math.Min(100, _cfg.AudioVolume)) / 100.0;
            for (int i = 0; i < n; i++)
            {
                double env = Math.Min(1, Math.Min(i / 400.0, (n - i) / 400.0));      // click-free fade in/out
                w.Write((short)(Math.Sin(2 * Math.PI * hz * i / rate) * env * vol * short.MaxValue));
            }
            w.Flush();
            return ms.ToArray();
        }

        public void Dispose() { _q.CompleteAdding(); if (_tts != null) _tts.Dispose(); }
    }
}
