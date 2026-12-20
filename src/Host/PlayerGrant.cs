using System;
using System.IO;
using UnityEngine;

#if DEV_QA_AUTO_GRANT
[assembly: System.Reflection.AssemblyDescription("DEV_QA_AUTO_GRANT")]
#endif

namespace ChronoArkGameBridge
{
    // One local Windows user is the trust boundary. No credential is exposed via HTTP.
    internal sealed class PlayerGrant
    {
        private readonly string directory;
        private readonly string session;
        private string file;
        private string published;
        private int port;
        internal string GrantId { get; private set; }
        private volatile string token;
        private int index;
        private float until;
        private string prompt;
        internal string Slot { get; private set; }

        internal PlayerGrant(string directory, string session)
        {
            this.directory = directory;
            this.session = session;
        }

        internal void Bind(int boundPort)
        {
            Revoke();
            port = boundPort;
            file = Path.Combine(directory, "control-" + port + ".key");
            // Only the listener that now owns this prefix may retire a crashed instance's file.
            if (File.Exists(file)) File.Delete(file);
        }

        internal bool Accepts(string value)
        {
            return !string.IsNullOrEmpty(value) && value == token;
        }

        internal bool Allows(string value, ActiveSaveSlotDto active)
        {
            return Accepts(value) && active != null && active.slotName == Slot && active.index == index;
        }

        // Capture the original issuer and key, never the current key at step time.
        // F8 + F9 on the same slot rotates the key and cannot revive a pending walk.
        internal Func<bool> BindCheck(string key, Func<ActiveSaveSlotDto> readSlot)
        {
            return () => Accepts(key) && Allows(key, readSlot());
        }

        internal void Grant(ActiveSaveSlotDto active)
        {
            Revoke();
            if (file == null || String.IsNullOrEmpty(session) || active == null || active.index < 0 || active.slotName != "Save" + (active.index + 1))
                throw new InvalidOperationException("No verified save slot.");
            string key = Guid.NewGuid().ToString("N");
            string id = Guid.NewGuid().ToString("N");
            string record = Newtonsoft.Json.JsonConvert.SerializeObject(new {
                sessionId = session, httpPort = port, writeSlot = active.slotName, grantId = id, token = key
            });
            Directory.CreateDirectory(directory);
            string temp = file + "." + id;
            try
            {
                File.WriteAllText(temp, record);
                if (File.Exists(file)) File.Replace(temp, file, null);
                else File.Move(temp, file);
            }
            finally { File.Delete(temp); }
            published = record;
            GrantId = id;
            Slot = active.slotName;
            index = active.index;
            token = key;
        }

        internal void Revoke()
        {
            string previous = published;
            token = null;
            published = null;
            GrantId = null;
            Slot = null;
            prompt = null;
            try { if (previous != null && File.ReadAllText(file) == previous) File.Delete(file); }
            catch (IOException) { }
            catch (UnauthorizedAccessException) { }
        }

#if DEV_QA_AUTO_GRANT
        // Once per instance. F8 revocation and slot changes must stay effective.
        private bool attempted;
        internal void TryQaGrant(ActiveSaveSlotDto active)
        {
            if (attempted || Slot != null || prompt != null || active == null ||
                active.slotName != QaBinding.Slot || active.index < 0 ||
                active.slotName != "Save" + (active.index + 1)) return;
            attempted = true;
            try { Grant(active); }
            catch (Exception ex) { Revoke(); Debug.LogWarning("[GameBridge] " + ex.Message); }
        }
#endif

        internal void Tick()
        {
            if (Slot != null && !Allows(token, WorldStateReader.ReadActiveSaveSlot())) Revoke();
            if (Input.GetKeyDown(KeyCode.F8))
            {
                if (Slot != null || prompt != null) { Revoke(); return; }
                ActiveSaveSlotDto active = WorldStateReader.ReadActiveSaveSlot();
                prompt = active == null ? "" : active.slotName;
                until = Time.realtimeSinceStartup + 12f;
            }
            if (prompt == null) return;
            if (Time.realtimeSinceStartup > until) { prompt = null; return; }
            if (prompt.Length > 0 && Input.GetKeyDown(KeyCode.F9))
            {
                ActiveSaveSlotDto active = WorldStateReader.ReadActiveSaveSlot();
                if (active == null || active.slotName != prompt) { Revoke(); return; }
                try { Grant(active); }
                catch (Exception ex) { Revoke(); Debug.LogWarning("[GameBridge] " + ex.Message); }
            }
        }

        internal void Draw()
        {
            if (Slot != null) GUI.Box(new Rect(8, 8, 255, 26), "GameBridge | " + Slot + " | F8: Revoke control");
            else if (prompt != null)
                GUI.Box(new Rect(8, 8, 400, 70), prompt.Length == 0
                    ? "GameBridge | Read only\nLoad a save first. F8: Close"
                    : "GameBridge | Allow local apps to control " + prompt +
                      "?\nActions can spend items and autosave.\nF9: Allow until exit or slot change     F8: Cancel");
        }
    }
}
