// Minimal reader for the iRacing SDK shared-memory telemetry (read-only).
using System;
using System.Collections.Generic;
using System.IO.MemoryMappedFiles;
using System.Text;
using System.Threading;

namespace GhostCoach
{
    public class IRVar
    {
        public string Name;
        public int Type;   // 0 char, 1 bool, 2 int, 3 bitfield, 4 float, 5 double
        public int Offset;
        public int Count;
    }

    public class IRSdk : IDisposable
    {
        const string MapName = "Local\\IRSDKMemMapFileName";
        const string EventName = "Local\\IRSDKDataValidEvent";

        MemoryMappedFile _mmf;
        MemoryMappedViewAccessor _view;
        EventWaitHandle _dataEvent;
        readonly Dictionary<string, IRVar> _vars = new Dictionary<string, IRVar>(StringComparer.OrdinalIgnoreCase);
        byte[] _buf = new byte[0];
        int _lastTick = -1;
        int _sessionInfoUpdate = -1;

        public string SessionInfoYaml { get; private set; }
        public bool SessionInfoChanged { get; private set; }

        public bool IsConnected
        {
            get
            {
                if (_view == null && !TryOpen()) return false;
                int status = _view.ReadInt32(4);
                return (status & 1) != 0;
            }
        }

        bool TryOpen()
        {
            try
            {
                _mmf = MemoryMappedFile.OpenExisting(MapName, MemoryMappedFileRights.Read);
                _view = _mmf.CreateViewAccessor(0, 0, MemoryMappedFileAccess.Read);
                try { _dataEvent = EventWaitHandle.OpenExisting(EventName); } catch { _dataEvent = null; }
                return true;
            }
            catch
            {
                Close();
                return false;
            }
        }

        void Close()
        {
            if (_view != null) { _view.Dispose(); _view = null; }
            if (_mmf != null) { _mmf.Dispose(); _mmf = null; }
            if (_dataEvent != null) { _dataEvent.Dispose(); _dataEvent = null; }
            _vars.Clear();
            _lastTick = -1;
            _sessionInfoUpdate = -1;
        }

        /// Waits for a new telemetry frame (up to timeoutMs). Returns true when a new frame was copied.
        public bool WaitForData(int timeoutMs)
        {
            if (!IsConnected)
            {
                Close();
                Thread.Sleep(Math.Min(timeoutMs, 500));
                return false;
            }
            if (_dataEvent != null) _dataEvent.WaitOne(timeoutMs);
            else Thread.Sleep(16);
            return ReadFrame();
        }

        bool ReadFrame()
        {
            int numVars = _view.ReadInt32(24);
            int varHeaderOffset = _view.ReadInt32(28);
            int numBuf = _view.ReadInt32(32);
            int bufLen = _view.ReadInt32(36);

            if (_vars.Count != numVars) LoadVarHeaders(numVars, varHeaderOffset);

            // session info
            SessionInfoChanged = false;
            int siUpdate = _view.ReadInt32(12);
            if (siUpdate != _sessionInfoUpdate)
            {
                int siLen = _view.ReadInt32(16);
                int siOff = _view.ReadInt32(20);
                var raw = new byte[siLen];
                _view.ReadArray(siOff, raw, 0, siLen);
                int end = Array.IndexOf(raw, (byte)0);
                if (end < 0) end = siLen;
                SessionInfoYaml = Encoding.GetEncoding(1252).GetString(raw, 0, end);
                _sessionInfoUpdate = siUpdate;
                SessionInfoChanged = true;
            }

            // pick the newest buffer
            int best = 0, bestTick = -1;
            for (int i = 0; i < numBuf && i < 4; i++)
            {
                int tick = _view.ReadInt32(48 + i * 16);
                if (tick > bestTick) { bestTick = tick; best = i; }
            }
            if (bestTick == _lastTick) return false;

            int bufOffset = _view.ReadInt32(48 + best * 16 + 4);
            if (_buf.Length != bufLen) _buf = new byte[bufLen];
            for (int attempt = 0; attempt < 2; attempt++)
            {
                _view.ReadArray(bufOffset, _buf, 0, bufLen);
                int tickAfter = _view.ReadInt32(48 + best * 16);
                if (tickAfter == bestTick) break;   // copy was consistent
                bestTick = tickAfter;
            }
            _lastTick = bestTick;
            return true;
        }

        void LoadVarHeaders(int numVars, int offset)
        {
            _vars.Clear();
            var name = new byte[32];
            for (int i = 0; i < numVars; i++)
            {
                long p = offset + i * 144L;
                var v = new IRVar();
                v.Type = _view.ReadInt32(p);
                v.Offset = _view.ReadInt32(p + 4);
                v.Count = _view.ReadInt32(p + 8);
                _view.ReadArray(p + 16, name, 0, 32);
                int end = Array.IndexOf(name, (byte)0);
                v.Name = Encoding.ASCII.GetString(name, 0, end < 0 ? 32 : end);
                _vars[v.Name] = v;
            }
        }

        public bool Has(string name) { return _vars.ContainsKey(name); }
        public IEnumerable<string> VarNames { get { return _vars.Keys; } }

        public float GetFloat(string name) { return GetFloat(name, 0); }
        public float GetFloat(string name, int index)
        {
            IRVar v;
            if (!_vars.TryGetValue(name, out v) || index >= v.Count) return 0f;
            switch (v.Type)
            {
                case 1: case 0: return _buf[v.Offset + index];
                case 2: case 3: return BitConverter.ToInt32(_buf, v.Offset + index * 4);
                case 4: return BitConverter.ToSingle(_buf, v.Offset + index * 4);
                case 5: return (float)BitConverter.ToDouble(_buf, v.Offset + index * 8);
            }
            return 0f;
        }

        public double GetDouble(string name)
        {
            IRVar v;
            if (!_vars.TryGetValue(name, out v)) return 0;
            if (v.Type == 5) return BitConverter.ToDouble(_buf, v.Offset);
            return GetFloat(name);
        }

        public int GetInt(string name) { return GetInt(name, 0); }
        public int GetInt(string name, int index)
        {
            IRVar v;
            if (!_vars.TryGetValue(name, out v) || index >= v.Count) return 0;
            switch (v.Type)
            {
                case 1: case 0: return _buf[v.Offset + index];
                case 2: case 3: return BitConverter.ToInt32(_buf, v.Offset + index * 4);
                case 4: return (int)BitConverter.ToSingle(_buf, v.Offset + index * 4);
                case 5: return (int)BitConverter.ToDouble(_buf, v.Offset + index * 8);
            }
            return 0;
        }

        public bool GetBool(string name) { return GetInt(name) != 0; }

        public void Dispose() { Close(); }
    }
}
