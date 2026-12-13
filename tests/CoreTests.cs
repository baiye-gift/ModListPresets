using System;
using System.IO;
using System.Linq;
using System.Collections.Generic;
using ModListPresets;

class CoreTests {
    static int count;
    static void Assert(bool condition, string name) { if (!condition) throw new Exception(name); Console.WriteLine("PASS " + name); count++; }
    static void Reject(Action action, string name) { bool rejected = false; try { action(); } catch { rejected = true; } Assert(rejected, name); }
    static Entry E(string id) { return new Entry { Platform = "Steam", Id = id, Title = "测试模组", Enabled = true }; }
    static Preset P(params Entry[] entries) { return new Preset { Name = "稳定清单", Mode = "EXPANSION1_ID", Mods = entries.ToList() }; }
    static void TestSnapshots(string root) {
        var off=E("2");off.Enabled=false;
        var target=new[]{off}.ToDictionary(x=>x.Key);
        var active=new[]{E("1"),E("2"),E("3"),E("2018291283")};
        var exceptions=new Dictionary<string,bool>{{active[2].Key,true}};
        var stopped=PresetCore.Stopping(active,target,exceptions);
        Assert(stopped.Select(e=>e.Id).SequenceEqual(new[]{"1","2"}),"Review includes in-list and outside changes and protects overrides and required tools");
        Assert(PresetCore.Stopping(Enumerable.Range(1,101).Select(i=>E(i.ToString())),target,null).Count==101,"Long disable list retains every entry");

        var snap=new Snapshot { Preset=P(E("1"),E("2")), Dlc=new[]{"B","A"} };
        snap.Preset.CreatedUtc="2026-01-01T00:00:00Z";
        string id=snap.Fingerprint();
        var db=new SnapshotStore(root);
        var info=db.Record(snap,"world1","One","01");
        string path=Path.Combine(root,"snapshots",id+".json");
        var original=File.ReadAllText(path);
        snap.Preset.Name="new title";
        snap.Preset.Mods[0].Title="renamed";
        snap.Preset.Mods.Add(new Entry { Platform="Local", Id="unused",Enabled=false });
        snap.Dlc=new[]{"A","B"};
        Assert(snap.Fingerprint()==id,"Ignore titles, disabled mods and DLC ordering");
        db.Record(snap,"world1","Renamed","02");
        db.Record(snap,"world2","Two","03");
        Assert(File.ReadAllText(path)==original && db.Items.Count==1,"Repeated visits leave the payload untouched");
        Assert(info.Visits.Count==2 && info.Visits["world1"].Count==2 && info.Visits["world1"].Colony=="Renamed","Colony rename and shared snapshot");
        snap.Preset.Mods.Reverse(); Assert(snap.Fingerprint()!=id,"Track load order"); snap.Preset.Mods.Reverse();
        snap.Preset.Mods[0].Enabled=false; Assert(snap.Fingerprint()!=id,"Track toggles"); snap.Preset.Mods[0].Enabled=true;
        snap.Preset.Mods[0].WorkshopVersion++; Assert(snap.Fingerprint()!=id,"Track Steam revisions"); snap.Preset.Mods[0].WorkshopVersion--;
        snap.Preset.Mods[0].Version="v2"; Assert(snap.Fingerprint()!=id,"Track mod version"); snap.Preset.Mods[0].Version=null;
        snap.Dlc=new[]{"A"}; Assert(snap.Fingerprint()!=id,"Track added DLC"); snap.Dlc=new[]{"B","A"};
        snap.Binaries.Add("Steam:1","abc"); Assert(snap.Fingerprint()!=id,"Track binary changes"); snap.Binaries.Clear();
        snap.Preset.GameVersion="new"; Assert(snap.Fingerprint()!=id,"Track game build");
        db.Record(snap,"world1","Renamed","04");
        snap.Preset.GameVersion=null;
        Assert(db.Record(snap,"world1","Renamed","05").Id==id && db.Items.Count==2,"A B A reuses A");
        info.Pinned=true; info.Name="Pinned"; db.Save();
        Reject(delegate {db.Remove(info);},"Pinned snapshot cannot be deleted");
        for(int i=0;i<8;i++) {
            snap.Preset.GameVersion=i.ToString();
            db.Record(snap,"world3","Three","1"+i,4,2);
        }
        db=new SnapshotStore(root);
        Assert(db.Items.Count==4 && db.Items.Any(x=>x.Pinned && x.Name=="Pinned"),"Cap and pin survive reload");
        Assert(db.Items.Count(x=>x.Visits.ContainsKey("world1"))==2,"Per-colony protection");
        Assert(db.Items.Max(x=>x.Last)=="17","Most recent survives");
        var remove=db.Items.First(x=>!x.Pinned); db.Remove(remove);
        Assert(new SnapshotStore(root).Items.Count==3,"Delete removes association and file");
        Reject(delegate {db.Load("../escape");},"Reject invalid IDs");
        File.WriteAllText(Path.Combine(root,"history","index.json"),"{");
        db=new SnapshotStore(root);
        Assert(db.Rebuilt && db.Items.Any(x=>x.Pinned),"Recover index from backup");
        File.WriteAllText(Path.Combine(root,"history","index.json.bak"),"{");
        db=new SnapshotStore(root);
        Assert(db.Items.Count==3 && db.Rebuilt,"Rebuild from surviving payloads");
        File.WriteAllText(path,"{");
        Reject(delegate {db.Load(id);},"Block malformed snapshot");
        snap.Preset.GameVersion=null;
        db.Record(snap,"world1","One","20");
        Assert(db.Load(id).Fingerprint()==id && Directory.GetFiles(Path.Combine(root,"snapshots"),"*.bad").Length==1,"Quarantine damaged payload and repair");
        var legacy=Newtonsoft.Json.JsonConvert.DeserializeObject<Settings>("{\"AutoBackup\":false}");
        Assert(legacy.AutoSnapshots && !legacy.AutoBackup,"Existing settings default to snapshots on");
        Reject(delegate {Newtonsoft.Json.JsonConvert.DeserializeObject<Preset>("{\"Schema\":1,\"Name\":\"a\",\"Mode\":\"\"}");},"Reject missing Mods");
        Reject(delegate {PresetCore.Validate(P());},"Reject empty preset");
        Assert(GitHubErrorClassifier.IsEmptyRepository(409,"{\"message\":\"Git Repository is empty.\"}"),"GitHub 409 empty repository support");
        var doc=new SyncDocument {Path="a.json",Preset=P(E("1"))};
        Assert(SyncPlanner.Build(new[]{doc},new SyncDocument[0]).Uploads.Count==1,"GitHub upload plan");
        Assert(SyncPlanner.Build(new[]{doc},new[]{doc}).Unchanged==1,"GitHub unchanged snapshot");
        Assert(SyncPlanner.Build(new[]{doc},new[]{new SyncDocument{Path="b.json",Preset=P(E("2"))}}).Issues.Count>0,"GitHub conflict prevention");
    }
    static void TestCleanupIntegrity(string root) {
        var store=new SnapshotStore(root);
        string latest=null;
        for(int i=0;i<101;i++) {
            var snap=new Snapshot { Preset=P(E((100000+i).ToString())), Dlc=new[]{"A"} };
            snap.Preset.CreatedUtc="2026-01-01T00:00:00Z";
            snap.Preset.GameVersion=i.ToString();
            latest=store.Record(snap,"colony","Test",i.ToString("D3"),100,5).Id;
        }
        Assert(store.Items.Count==100,"Cleanup retains configured snapshot cap");
        string latestPath=Path.Combine(root,"snapshots",latest+".json");
        File.WriteAllText(latestPath,"{broken");
        var next=new Snapshot { Preset=P(E("999999")), Dlc=new[]{"A"} };
        next.Preset.CreatedUtc="2026-01-01T00:00:00Z"; next.Preset.GameVersion="new";
        store.Record(next,"colony","Test","zzz",100,5);
        Assert(store.Items.Count==101 && !String.IsNullOrEmpty(store.CleanupBlockedReason),"Corrupt protected snapshot pauses automatic cleanup with a visible reason");
        Assert(File.Exists(latestPath) && File.Exists(Path.Combine(root,"history","index.json")),"Cleanup pause preserves damaged payload and valid index");
    }
    static void TestLibrary(string folder) {
        Directory.CreateDirectory(folder);
        string file = Path.Combine(folder, "preset.json");
        var library = new PresetLibrary();
        PresetCore.WriteJson(file, P(E("1")));
        Assert(library.Load(folder).Single().Preset.Name == "稳定清单", "Library reads valid preset");
        using (var locked = new FileStream(file, FileMode.Open, FileAccess.ReadWrite, FileShare.None)) {
            var repeated = library.Load(folder).Single();
            Assert(repeated.Preset != null && repeated.Preset.Name == "稳定清单", "Repeated library search does not reread unchanged JSON");
        }
        var changed = P(E("2")); changed.Name = "更新后的清单";
        PresetCore.WriteJson(file, changed);
        Assert(library.Load(folder).Single().Preset.Mods.Single().Id == "2", "Library reloads modified preset");
        var before = new FileInfo(file); long length = before.Length; var stamp = before.LastWriteTimeUtc;
        string text = File.ReadAllText(file).Replace("更新后的清单", "改动后的清单");
        File.WriteAllText(file, text, new System.Text.UTF8Encoding(false));
        File.SetLastWriteTimeUtc(file, stamp.AddSeconds(2));
        Assert(new FileInfo(file).Length == length && library.Load(folder).Single().Preset.Name == "改动后的清单", "Library detects same-size edit with changed timestamp");
        string second = Path.Combine(folder, "second.json");
        PresetCore.WriteJson(second, P(E("3")));
        Assert(library.Load(folder).Count == 2, "Library discovers added preset");
        File.Delete(second);
        Assert(library.Load(folder).Count == 1, "Library removes deleted preset from results");
        string corrupt = Path.Combine(folder, "corrupt.json"); File.WriteAllText(corrupt, "{broken");
        var mixed = library.Load(folder);
        Assert(mixed.Count == 2 && mixed.Single(f => f.Path == corrupt).Error != null && mixed.Single(f => f.Path == file).Preset != null,
            "Corrupt library file reports error without hiding valid presets");
        PresetCore.WriteJson(corrupt, P(E("4")));
        Assert(library.Load(folder).Single(f => f.Path == corrupt).Preset.Mods.Single().Id == "4", "Library retries repaired file");
        var cold = new PresetLibrary();
        using (var locked = new FileStream(file, FileMode.Open, FileAccess.ReadWrite, FileShare.None))
            Assert(cold.Load(folder).Single(f => f.Path == file).Error != null, "Library reports transient read failure");
        Assert(cold.Load(folder).Single(f => f.Path == file).Preset != null, "Library retries transient failure after file unlock");
        var unchangedMetadata = new FileInfo(file);
        var modifiedUtc = unchangedMetadata.LastWriteTimeUtc;
        var createdUtc = unchangedMetadata.CreationTimeUtc;
        File.WriteAllText(file, File.ReadAllText(file).Replace("改动后的清单", "同步后的清单"), new System.Text.UTF8Encoding(false));
        File.SetLastWriteTimeUtc(file, modifiedUtc); File.SetCreationTimeUtc(file, createdUtc);
        cold.Invalidate();
        Assert(cold.Load(folder).Single(f => f.Path == file).Preset.Name == "同步后的清单", "Explicit reload detects equal-size edit with preserved timestamps");
    }
    static int Main() {
        string folder = Path.Combine(Path.GetTempPath(), "oni-presets-tests-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(folder);
        try {
            Assert(!new Settings().AutoBackup, "Automatic backup defaults off");
            var list = new List<int> {1,2,3,4}; PresetCore.Move(list, 3, 0);
            Assert(list.SequenceEqual(new [] {4,1,2,3}), "Move last to first shifts others");
            PresetCore.Move(list, 0, 3); Assert(list.SequenceEqual(new [] {1,2,3,4}), "Move first to last");
            PresetCore.Move(list, 1, 1); Assert(list.SequenceEqual(new [] {1,2,3,4}), "Same position preserves list");
            Reject(delegate { PresetCore.Move(list, 1, -1); }, "Reject negative position");
            Reject(delegate { PresetCore.Move(list, 1, 4); }, "Reject out of range");
            Assert(list.SequenceEqual(new [] {1,2,3,4}), "Rejected move does not mutate");
            var installed = new [] {E("1"),E("2"),E("3"),E("4")};
            var ordered = PresetCore.Ordered(P(E("3"), E("99"), E("1")), installed);
            Assert(ordered.Select(x => x.Id).SequenceEqual(new [] {"3","1","2","4"}), "Cross-machine missing items skipped; unlisted order preserved");
            var states = new Dictionary<string,bool>(); var enabledEntry = E("1"); enabledEntry.Enabled = true;
            Assert(PresetCore.DesiredEnabled(enabledEntry, enabledEntry.Key, states), "Preview defaults to saved enabled state");
            states[enabledEntry.Key] = false;
            Assert(!PresetCore.DesiredEnabled(enabledEntry, enabledEntry.Key, states), "Preview can override enabled to disabled");
            var disabledEntry = E("2"); disabledEntry.Enabled = false; states[disabledEntry.Key] = true;
            Assert(PresetCore.DesiredEnabled(disabledEntry, disabledEntry.Key, states), "Preview can override disabled to enabled");
            Assert(!PresetCore.DesiredEnabled(null, "Steam:3", states), "Unlisted mod defaults to disabled");
            Assert(PresetCore.DesiredEnabled(null, "Steam:2018291283", states), "Import keeps unlisted Mod Updater enabled");
            var updater = E("2018291283"); updater.Enabled = false; states[updater.Key] = false;
            Assert(PresetCore.DesiredEnabled(updater, updater.Key, states), "Disable-all cannot disable required Mod Updater");
            states["Local:ModListPresets"] = false;
            Assert(PresetCore.DesiredEnabled(null, "Local:ModListPresets", states), "Preview keeps unlisted recovery tool enabled");
            Assert(PresetCore.DesiredEnabled(null, "Local:renamed-tool", null, "Local.ModListPresets"), "Recovery tool protection follows installed static ID");
            Assert(PresetCore.DesiredEnabled(null, "Local:local-updater", null, "PeterHan.ModUpdateDate"), "Local Mod Updater protection follows installed static ID");
            Assert(!PresetCore.DesiredEnabled(null, "Local:2018291283", null), "Workshop protection does not match another platform");
            Assert(!PresetCore.DesiredEnabled(null, "Steam:ModListPresets", null), "Recovery tool source ID does not match another platform");
            Assert(!PresetCore.DesiredEnabled(null, "Steam:20182912830", null), "Workshop protection uses exact ID");
            var ordinary = E("5"); ordinary.Enabled = false; ordinary.StaticId = "PeterHan.ModUpdateDate";
            Assert(!PresetCore.DesiredEnabled(ordinary, ordinary.Key, null, "Other.Mod"), "Saved static ID cannot protect unrelated installed mod");
            Assert(PresetCore.IsRequiredTool(new Entry { Platform = "Steam", Id = "2018291283" }), "Required tool marker recognizes official updater");
            Assert(PresetCore.IsRequiredTool(new Entry { Platform = "Local", Id = "renamed", StaticId = "Local.ModListPresets" }), "Required tool marker recognizes renamed recovery tool");
            Assert(!PresetCore.IsRequiredTool(E("5")), "Required tool marker leaves ordinary mod editable");
            var local = new Entry { Platform = "Local", Id = "1", StaticId = "same" };
            installed[0].StaticId = "same";
            ordered = PresetCore.Ordered(P(local), new [] {installed[0],local});
            Assert(Object.ReferenceEquals(ordered[0],local), "Source identity distinguishes local and workshop");
            Reject(delegate { PresetCore.Validate(P(E("1"), E("1"))); }, "Duplicate identities rejected");
            Reject(delegate { var p=P(); p.Schema=2; PresetCore.Validate(p); }, "Future schema rejected");
            Reject(delegate { var p=P(); p.Mode="DLC5_ID"; PresetCore.Validate(p); }, "Invalid game mode rejected");
            Reject(delegate { PresetCore.Validate(P(E("http://invalid"))); }, "Invalid workshop ID rejected");
            Reject(delegate { var p=P(); p.Name=" "; PresetCore.Validate(p); }, "Empty name rejected");
            Reject(delegate { var p=P(); p.Mods=null; PresetCore.Validate(p); }, "Missing array rejected");
            string file = Path.Combine(folder,"清单.json"); var saved=P(E("3231839363"), E("3746975301")); saved.Mods[0].Enabled=false;
            PresetCore.WriteJson(file,saved); var loaded=PresetCore.Read(file);
            Assert(loaded.Name==saved.Name && !loaded.Mods[0].Enabled && loaded.Mods[1].Enabled, "Unicode export/import preserves enabled and disabled states");
            saved.Name="第二版"; PresetCore.WriteJson(file,saved);
            Assert(PresetCore.Read(file).Name=="第二版", "Atomic replacement readable");
            Assert(Directory.GetFiles(folder,"*.tmp").Length==0, "Atomic writes leave no temporary files");
            File.WriteAllText(file,"{broken"); Reject(delegate { PresetCore.Read(file); }, "Corrupt JSON rejected");
            File.WriteAllText(file,"{\"$type\":\"Untrusted.Type, Unknown\",\"Name\":\"安全\",\"Mode\":\"\",\"Schema\":1,\"Mods\":[{\"Platform\":\"Steam\",\"Id\":\"1\"}]}");
            Assert(PresetCore.Read(file).Name=="安全", "JSON type metadata cannot instantiate types");
            File.WriteAllText(file,new string('x',4*1024*1024+1)); Reject(delegate { PresetCore.Read(file); }, "Oversized file rejected");
            Assert(PresetCore.NewFile(folder)!=PresetCore.NewFile(folder), "Save names unique without overwriting presets");
            string managed = Path.Combine(folder, "preset.json");
            Assert(PresetCore.IsManagedPresetFile(folder, managed), "Managed preset deletion accepts direct JSON child");
            Assert(!PresetCore.IsManagedPresetFile(folder, Path.Combine(folder, "nested", "preset.json")), "Managed preset deletion rejects nested path");
            Assert(!PresetCore.IsManagedPresetFile(folder, Path.Combine(folder, "preset.txt")), "Managed preset deletion rejects other extensions");
            File.WriteAllText(managed, "{}"); PresetCore.DeleteManagedPreset(folder, managed);
            Assert(!File.Exists(managed), "Managed preset deletion removes selected file");
            Reject(delegate { PresetCore.DeleteManagedPreset(folder, Path.Combine(folder, "nested", "preset.json")); }, "Managed preset deletion blocks outside direct child");
            TestSnapshots(Path.Combine(folder,"history-test"));
            TestCleanupIntegrity(Path.Combine(folder,"cleanup-integrity"));
            TestLibrary(Path.Combine(folder, "library"));
            Console.WriteLine("TOTAL: " + count + " passed"); return 0;
        } catch(Exception e) { Console.Error.WriteLine(e); return 1; }
        finally { Directory.Delete(folder,true); }
    }
}
