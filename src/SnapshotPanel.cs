using System;
using System.IO;
using System.Linq;
using System.Collections.Generic;
using Newtonsoft.Json;
using UnityEngine;
using TMPro;

namespace ModListPresets {
    public sealed partial class PresetPanel {
        KButton historyTab;
        SnapshotStore history;
        Snapshot comparing;
        bool pinsOnly;
        string pendingSummary;
        static readonly Color Mint = new Color(.57f,.88f,.79f,1f);
        static readonly Color Accent = new Color(.76f,.29f,.49f,1f);

        void SnapshotToolbar() {
            searchInput=Input(toolbar,"搜索快照或殖民地",0f);
            WireSearch(searchInput);
            CloneButton(toolbar,pinsOnly ? "显示全部" : "只看收藏",delegate {
                pinsOnly=!pinsOnly; RequestScrollToTop(); RenderToolbar(); RenderRows();
            },100f);
            CloneButton(toolbar,settings.AutoSnapshots ? "自动记录 · 开" : "自动记录 · 关",ToggleSnapshots,142f);
        }
        void ToggleSnapshots() {
            var updated=new Settings { AutoBackup=settings.AutoBackup, GitHubRepository=settings.GitHubRepository,
                AutoSnapshots=!settings.AutoSnapshots };
            PresetCore.WriteJson(Path.Combine(GameBridge.Root,"settings.json"),updated);
            settings=updated;
            CloseDialog();
            RenderToolbar();
            RenderRows();
            Say(settings.AutoSnapshots ? "下次进入殖民地时将自动记录模组组合。" : "已停止自动记录，现有快照会保留。");
        }
        void RenderSnapshots() {
            if (history==null) history=new SnapshotStore(GameBridge.Root);
            summary.text=history.Items.Count+" 份快照    ·    "+history.Items.SelectMany(x=>x.Visits.Keys).Distinct().Count()+
                " 个殖民地    ·    相同组合只记录一次，收藏后不会自动清理。";
            if (history.Rebuilt || history.BadFiles>0) Say("已尝试从备份或快照文件恢复索引，部分关联可能缺失。无法读取 "+history.BadFiles+" 份。",true);
            if (!String.IsNullOrEmpty(SnapshotRuntime.LastCleanupWarning)) Say("上次记录 · "+SnapshotRuntime.LastCleanupWarning,true);
            int shown=0;
            foreach (var item in history.Items.OrderByDescending(x=>x.Pinned).ThenByDescending(x=>x.Last,StringComparer.Ordinal)) {
                var info=item;
                string names=String.Join("、",info.Visits.Values.OrderByDescending(v=>v.Last).Select(v=>v.Colony).ToArray());
                if ((pinsOnly && !info.Pinned) || !Matches(info.Title+" "+names)) continue;
                shown++;
                bool live=SnapshotRuntime.Current==info.Id;
                var row=Row(rows,80f,live ? new Color(.19f,.30f,.33f,1f) : RowColor);
                var stripe=Box(row,"Marker",info.Pinned ? WarningInk : (live ? Mint : HandleColor));
                Width(stripe.gameObject,4f);
                string line=(live ? "本次启动   " : "")+info.Title+"   ·   "+info.Size+" 个模组";
                Label(row,line+"\n"+FormatCreatedUtc(info.Last)+"   ·   进入 "+info.Visits.Values.Sum(v=>v.Count)+" 次   ·   "+names,0f,15f,live ? Mint : Ink);
                CloneButton(row,info.Pinned ? "已收藏" : "收藏",delegate {
                    info.Pinned=!info.Pinned; history.Save(); RenderRows();
                },78f);
                CloneButton(row,"对比",delegate {
                    var payload=history.Load(info.Id);
                    payload.Preset.Name=info.Title;
                    Preview(payload.Preset,null,payload);
                },72f);
                KButton more=null;
                more=CloneButton(row,"更多",delegate { SnapshotMenu(info,more); },72f);
            }
            if (shown==0) EmptyRow(history.Items.Count==0 ?
                (settings.AutoSnapshots ? "进入殖民地后，第一份快照会出现在这里。" : "自动记录已关闭，可在上方开启。") : pinsOnly ? (String.IsNullOrWhiteSpace(search) ? "还没有收藏。点击上方“显示全部”，选择要收藏的快照。" : "收藏中没有匹配项。清空搜索或切换到“显示全部”。") : "没有匹配的快照。");
        }
        void SnapshotMenu(SnapshotInfo info,KButton anchor) {
            var actions=new List<KeyValuePair<string,System.Action>>();
            actions.Add(MenuItem("另存为清单",delegate { NameSnapshot(info,true); }));
            actions.Add(MenuItem("重命名",delegate { NameSnapshot(info,false); }));
            actions.Add(MenuItem("导出副本",delegate {
                var copy=history.Load(info.Id).Preset;
                copy.Name=info.Title;
                PresetCore.WriteJson(PresetCore.NewFile(GameBridge.ExportFolder),copy);
                CloseDialog(); OpenFolder(GameBridge.ExportFolder);
            }));
            if (!info.Pinned) actions.Add(MenuItem("删除快照…",delegate {
                ShowDialog("删除快照",184f,delegate(RectTransform body) {
                    Label(body,"删除「"+info.Title+"」及其历史关联？不会删除游戏存档。",0f,15f,WarningInk);
                    var row=Row(body,42f,Color.clear);
                    CloneButton(row,"取消",CloseDialogAction,90f);
                    CloneButton(row,"删除",delegate { history.Remove(info); CloseDialog(); RenderRows(); },90f);
                });
            }));
            ShowMenu(anchor,164f,actions);
        }
        void NameSnapshot(SnapshotInfo info,bool copy) {
            ShowDialog(copy ? "另存为手动清单" : "快照名称",208f,delegate(RectTransform body) {
                var field=Input(body,"名称",0f);
                field.characterLimit=100; field.text=info.Title;
                var error=Label(body,copy ? "只保存模组列表，不包含殖民地信息。" : "改名不会改变快照指纹。",0f,14f,MutedInk);
                var row=Row(body,42f,Color.clear);
                CloneButton(row,"取消",CloseDialogAction,90f);
                CloneButton(row,"保存",delegate {
                    try {
                        string name=field.text.Trim();
                        if (name.Length==0 || name.Any(char.IsControl)) throw new InvalidDataException("请输入有效名称。");
                        if (copy) {
                            RequireSyncIdle();
                            if (library.Load(GameBridge.Library).Any(x=>x.Preset!=null && SyncPlanner.NameKey(x.Preset.Name)==SyncPlanner.NameKey(name)))
                                throw new InvalidDataException("清单库已有此名称。");
                            var preset=history.Load(info.Id).Preset;
                            preset.Name=name;
                            PresetCore.WriteJson(PresetCore.NewFile(GameBridge.Library),preset);
                            library.Invalidate();
                        } else { info.Name=name; history.Save(); }
                        CloseDialog(); RenderRows(); Say(copy ? "已加入清单库。" : "已保存快照名称。");
                    } catch (Exception e) { error.text=e.Message; error.color=WarningInk; }
                },90f);
            });
        }
        void ConfirmApply() {
            RenderRows();
            var target=selected.Mods.ToDictionary(e=>e.Key);
            var installed=GameBridge.Manager.mods.Where(GameBridge.Installed).Select(GameBridge.Describe).ToList();
            var stopping=PresetCore.Stopping(installed,target,previewOverrides);
            ShowDialog(comparing!=null ? "恢复快照" : "应用清单",324f,delegate(RectTransform body) {
                Label(body,pendingSummary,0f,15f,Ink);
                string warning="将按预览修改启停状态和加载顺序。缺失项跳过，不会下载或回退模组版本。";
                if (comparing!=null && (comparing.Preset.GameVersion!=GameBridge.GameVersion ||
                    !new HashSet<string>(comparing.Dlc).SetEquals(DlcManager.GetActiveDLCIds()))) warning="游戏版本或 DLC 不同。"+warning;
                Label(body,warning,0f,14f,WarningInk);
                if (comparing!=null) Label(body,"只恢复启停与顺序，不恢复 DLL、配置或存档。",0f,14f,MutedInk);
                var row=Row(body,42f,Color.clear);
                CloneButton(row,"取消",CloseDialogAction,96f);
                var review=CloneButton(row,"停用名单（"+stopping.Count+"）",delegate {
                    ShowStopping(stopping,target,0);
                },144f);
                review.isInteractable=stopping.Count>0;
                CloneButton(row,comparing==null ? "确认应用" : "确认恢复",delegate {
                    var live=GameBridge.Manager.mods.Where(GameBridge.Installed).Select(GameBridge.Describe).ToList();
                    if(!live.Select(e=>new { e.Key,e.Enabled,e.StaticId }).SequenceEqual(installed.Select(e=>new { e.Key,e.Enabled,e.StaticId }))){
                        CloseDialog(); RenderRows(); Say("已安装模组或顺序发生变化，请重新核对预览。",true); return;
                    }
                    CloseDialog(); ApplyPreview();
                },130f);
            });
        }
        void ShowStopping(List<Entry> stopping,IDictionary<string,Entry> target,int page) {
            const int perPage=5;
            int pages=(stopping.Count+perPage-1)/perPage;
            ShowDialog("将停用 "+stopping.Count+" 个模组 · "+(page+1)+" / "+pages,434f,delegate(RectTransform detail) {
                Label(detail,"清单外项目排在前面。返回预览可逐项修改。",0f,14f,MutedInk);
                foreach(var entry in stopping.Skip(page*perPage).Take(perPage)){
                    string scope=target.ContainsKey(entry.Key) ? "清单内" : "清单外";
                    var label=Label(detail,scope+"  ·  "+entry.Title+"\n"+entry.Platform+"  ·  "+entry.Id,0f,14f,Ink);
                    Height(label.gameObject,46f);
                }
                var row=Row(detail,42f,Color.clear);
                CloneButton(row,"上一页",delegate { ShowStopping(stopping,target,page-1); },92f).isInteractable=page>0;
                CloneButton(row,"下一页",delegate { ShowStopping(stopping,target,page+1); },92f).isInteractable=page+1<pages;
                CloneButton(row,"返回确认",ConfirmApply,110f);
                CloneButton(row,"回预览",CloseDialogAction,88f);
            });
        }
    }
}
