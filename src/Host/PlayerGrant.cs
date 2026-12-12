using System;
using System.IO;
using UnityEngine;

namespace ChronoArkGameBridge
{
    // One local Windows user is the trust boundary. No credential is exposed via HTTP.
    internal sealed class PlayerGrant
    {
        private readonly string file;
        private volatile string token;
        private int index;
        private float until;
        private string prompt;
        internal string Slot { get; private set; }

        internal PlayerGrant(string directory)
        {
            file = Path.Combine(directory, "control-18765.key");
        }

        internal bool Accepts(string value)
        {
            return !string.IsNullOrEmpty(value) && value == token;
        }

        internal bool Allows(string value, ActiveSaveSlotDto active)
        {
            return Accepts(value) && active != null && active.slotName == Slot && active.index == index;
        }

        internal void Grant(ActiveSaveSlotDto active)
        {
            Revoke();
            if (active == null || active.index < 0 || active.slotName != "Save" + (active.index + 1))
                throw new InvalidOperationException("No verified save slot.");
            string key = Guid.NewGuid().ToString("N");
            Directory.CreateDirectory(Path.GetDirectoryName(file));
            File.WriteAllText(file, key);
            Slot = active.slotName;
            index = active.index;
            token = key;
        }

        internal void Revoke()
        {
            string previous = token;
            token = null;
            Slot = null;
            prompt = null;
            try { if (previous != null && File.ReadAllText(file) == previous) File.Delete(file); }
            catch (IOException) { }
            catch (UnauthorizedAccessException) { }
        }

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
