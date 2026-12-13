using System;
using System.IO;
using System.Linq;
using System.Collections.Generic;
using System.Security.Cryptography;
using System.Text;
using Newtonsoft.Json;

namespace ModListPresets {
    // Payloads are immutable. Names, pins and colony visits live only in the local index.
    public sealed class Snapshot {
        public Preset Preset;
        public string[] Dlc;
        public Dictionary<string,string> Binaries = new Dictionary<string,string>();
        public static string Hash(Stream stream) {
            using (var sha = SHA256.Create())
                return BitConverter.ToString(sha.ComputeHash(stream)).Replace("-", "").ToLowerInvariant();
        }
        public string Fingerprint() {
            if (Dlc == null || Binaries == null) throw new InvalidDataException("快照缺少版本信息。");
            PresetCore.Validate(Preset);
            var active = Preset.Mods.Where(e => e.Enabled).Select(e => new {
                e.Key, e.Version, Revision = e.Platform == "Steam" ? e.WorkshopVersion : 0,
                Digest = Binaries.ContainsKey(e.Key) ? Binaries[e.Key] : ""
            }).ToArray();
            if (active.Length == 0) throw new InvalidDataException("未检测到已加载的模组。");
            var text = JsonConvert.SerializeObject(new { Preset.Mode, Preset.GameVersion,
                Packs = Dlc.OrderBy(x => x,StringComparer.Ordinal).ToArray(), active }, Formatting.None, PresetCore.JsonSettings);
            using (var data = new MemoryStream(Encoding.UTF8.GetBytes(text))) return Hash(data);
        }
    }

    public sealed class Visit {
        public string Colony, Last;
        public int Count;
    }
    public sealed class SnapshotInfo {
        public string Id, Name, First, Last;
        public int Size;
        public bool Pinned;
        public Dictionary<string,Visit> Visits = new Dictionary<string,Visit>();
        [JsonIgnore] public string Title { get { return String.IsNullOrWhiteSpace(Name) ? "快照 " + Id.Substring(0,8) : Name; } }
    }
    public sealed class SnapshotStore {
        readonly string folder, index;
        public readonly List<SnapshotInfo> Items = new List<SnapshotInfo>();
        public int BadFiles;
        public bool Rebuilt;
        public string CleanupBlockedReason;
        public SnapshotStore(string root) {
            folder = Path.Combine(root,"snapshots");
            index = Path.Combine(root,"history","index.json");
            var known = new Dictionary<string, SnapshotInfo>();
            foreach (var file in new[]{index,index+".bak"}) {
                if (!File.Exists(file)) continue;
                try {
                    var data = Read<List<SnapshotInfo>>(file);
                    if (data.Any(x => x == null || !Valid(x.Id) || x.Visits == null ||
                        x.Visits.Values.Any(v => v == null || v.Last == null))) throw new InvalidDataException();
                    known = data.ToDictionary(x => x.Id);
                    break;
                } catch (JsonException) { Rebuilt = true; }
                  catch (InvalidDataException) { Rebuilt = true; }
                  catch (ArgumentException) { Rebuilt = true; }
            }
            if (!Directory.Exists(folder)) return;
            foreach (var file in Directory.GetFiles(folder,"*.json")) {
                var id = Path.GetFileNameWithoutExtension(file);
                if (!Valid(id)) continue;
                SnapshotInfo existing;
                if (known.TryGetValue(id,out existing)) Items.Add(existing);
                else {
                    try { Items.Add(Info(id,Load(id))); Rebuilt = true; }
                    catch (Exception) { BadFiles++; }
                }
            }
        }
        static bool Valid(string id) { return id != null && id.Length == 64 && id.All(c => "0123456789abcdef".Contains(c)); }
        static T Read<T>(string file) where T:class {
            var info = new FileInfo(file);
            if (info.Length > 16777216 || (info.Attributes & FileAttributes.ReparsePoint) != 0)
                throw new InvalidDataException("快照文件过大或是链接。");
            var result = JsonConvert.DeserializeObject<T>(File.ReadAllText(file),PresetCore.JsonSettings);
            if (result == null) throw new InvalidDataException("文件内容为空。");
            return result;
        }
        string Payload(string id) {
            if (!Valid(id)) throw new InvalidDataException("无效快照编号。");
            return Path.Combine(folder,id+".json");
        }
        public Snapshot Load(string id) {
            var snap = Read<Snapshot>(Payload(id));
            if (snap.Fingerprint()!=id) throw new InvalidDataException("快照校验失败，已阻止恢复。");
            return snap;
        }
        static SnapshotInfo Info(string id, Snapshot snap) {
            return new SnapshotInfo { Id=id, First=snap.Preset.CreatedUtc, Last=snap.Preset.CreatedUtc,
                Size=snap.Preset.Mods.Count(e => e.Enabled) };
        }
        public void Save() {
            if (File.Exists(index) && !Rebuilt) File.Copy(index,index+".bak",true);
            PresetCore.WriteJson(index,Items);
        }
        public SnapshotInfo Record(Snapshot snap, string key, string colony, string now, int limit=100, int keep=5) {
            var id=snap.Fingerprint();
            var file=Payload(id);
            var info=Items.FirstOrDefault(x => x.Id==id);
            if (File.Exists(file)) {
                try { Load(id); }
                catch (JsonException) { Quarantine(file); }
                catch (InvalidDataException) { Quarantine(file); }
            }
            if (!File.Exists(file)) PresetCore.WriteJson(file,snap);
            if (info==null) { info=Info(id,snap); Items.Add(info); }
            foreach (var other in Items.Where(x=>x.Visits.ContainsKey(key))) other.Visits[key].Colony=colony;
            Visit visit;
            if (!info.Visits.TryGetValue(key,out visit)) info.Visits[key]=visit=new Visit();
            visit.Colony=colony;
            info.Last=visit.Last=now;
            visit.Count++;
            Save();
            if (Items.Count>limit && !Rebuilt && BadFiles==0) {
                var safe = new HashSet<string>(Items.Where(x=>x.Pinned || x.Visits.Count==0).Select(x=>x.Id)) { id };
                foreach (var group in Items.SelectMany(x=>x.Visits.Select(v=>new {x.Id,v.Key,v.Value.Last})).GroupBy(x=>x.Key))
                    foreach (var row in group.OrderByDescending(x=>x.Last,StringComparer.Ordinal).Take(keep)) safe.Add(row.Id);
                foreach (var protectedId in safe) {
                    try { Load(protectedId); }
                    catch (Exception e) {
                        var protectedInfo=Items.FirstOrDefault(x=>x.Id==protectedId);
                        CleanupBlockedReason="自动清理已暂停：受保护的快照「"+
                            (protectedInfo==null ? protectedId.Substring(0,8) : protectedInfo.Title)+
                            "」无法读取（"+e.Message+"）。修复或移走损坏文件后可再次记录。";
                        return info;
                    }
                }
                foreach (var old in Items.Where(x=>!safe.Contains(x.Id)).OrderBy(x=>x.Last,StringComparer.Ordinal).Take(Items.Count-limit).ToList()) {
                    File.Delete(Payload(old.Id));
                    Items.Remove(old);
                }
                Save();
            }
            return info;
        }
        static void Quarantine(string file) { File.Move(file,file+"."+Guid.NewGuid().ToString("N")+".bad"); }
        public void Remove(SnapshotInfo info) {
            if (info.Pinned || !Items.Contains(info)) throw new InvalidOperationException("请先取消收藏。");
            File.Delete(Payload(info.Id));
            Items.Remove(info);
            Save();
        }
    }
}
