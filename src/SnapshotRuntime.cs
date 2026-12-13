using System;
using System.Collections;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using HarmonyLib;
using KMod;
using Newtonsoft.Json;
using UnityEngine;

namespace ModListPresets {
    [HarmonyPatch(typeof(Game), "OnSpawn")]
    public static class SnapshotRuntime {
        static readonly List<Mod> BootOrder = new List<Mod>();
        static Snapshot startup;
        static readonly Dictionary<string,string> Digests = new Dictionary<string,string>();
        public static string LastCleanupWarning { get; private set; }
        public static string Current { get; private set; }
        // Keep process order, not changes pending a restart in the Mods screen.
        public static bool BinaryDiff(Snapshot snapshot,string key) {
            string saved,current;
            return snapshot.Binaries.TryGetValue(key,out saved) && Digests.TryGetValue(key,out current) && saved!=current;
        }
        public static void Remember(IEnumerable<Mod> mods) {
            BootOrder.Clear();
            BootOrder.AddRange(mods);
            foreach (var m in BootOrder) {
                try {
                    if (m.loaded_content == 0 || m.label.distribution_platform.ToString()!="Local") continue;
                    var path=m.ContentPath;
                    if (!Directory.Exists(path)) continue;
                    var hashes = new List<string>();
                    foreach (var dll in Directory.GetFiles(path,"*.dll").OrderBy(x=>x,StringComparer.Ordinal))
                        using (var stream=File.OpenRead(dll)) hashes.Add(Snapshot.Hash(stream));
                    if (hashes.Count>0) Digests[GameBridge.Describe(m).Key]=String.Join(".",hashes.ToArray());
                } catch (Exception e) { Debug.LogWarning("[ModListPresets] Local fingerprint: "+e.Message); }
            }
        }
        public static void Postfix(Game __instance) {
            __instance.StartCoroutine(AfterLoad(__instance));
        }
        static IEnumerator AfterLoad(Game game) {
            while (game!=null && Game.Instance==game && !game.GameStarted()) yield return null;
            yield return null;
            yield return null;
            if (game==null || Game.Instance!=game || SaveLoader.Instance==null) yield break;
            try {
                string settingsFile=Path.Combine(GameBridge.Root,"settings.json");
                if (File.Exists(settingsFile) && !(JsonConvert.DeserializeObject<Settings>(File.ReadAllText(settingsFile),
                    PresetCore.JsonSettings) ?? new Settings()).AutoSnapshots) yield break;
                if (startup==null) {
                    var active=new List<Entry>();
                    IEnumerable<Mod> mods=BootOrder.Count>0 ? BootOrder : GameBridge.Manager.mods;
                    foreach (var m in mods.Where(x=>x.loaded_content!=0)) {
                        var entry=GameBridge.Describe(m);
                        entry.Enabled=true;
                        active.Add(entry);
                    }
                    startup=new Snapshot { Preset=new Preset { Name="自动快照", Mode=GameBridge.ActiveMode,
                        GameVersion=GameBridge.GameVersion, Mods=active }, Dlc=DlcManager.GetActiveDLCIds().ToArray(), Binaries=Digests };
                }
                var world=SaveLoader.Instance.GameInfo;
                var now=System.DateTime.UtcNow.ToString("o");
                startup.Preset.CreatedUtc=now;
                var store=new SnapshotStore(GameBridge.Root);
                var info=store.Record(startup,SaveGame.GetSaveUniqueID(world),world.baseName,now);
                Current=info.Id;
                LastCleanupWarning=store.CleanupBlockedReason;
                if(!String.IsNullOrEmpty(LastCleanupWarning)) Debug.LogWarning("[ModListPresets] "+LastCleanupWarning);
                Debug.Log("[ModListPresets] Snapshot "+info.Id.Substring(0,8)+" ("+info.Size+" mods)");
            } catch (Exception e) { Debug.LogWarning("[ModListPresets] Snapshot skipped: "+e); }
        }
    }
}
