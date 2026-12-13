using System;
using System.Collections.Generic;
using Process = System.Diagnostics.Process;
using System.Diagnostics;
using Object = UnityEngine.Object;
using Action = System.Action;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Net;
using System.Reflection;
using System.Runtime.CompilerServices;
using System.Runtime.InteropServices;
using System.Security.Cryptography;
using System.Text;
using System.Text.RegularExpressions;
using System.Threading;
using System.Threading.Tasks;
using HarmonyLib;
using KMod;
using Newtonsoft.Json;
using Newtonsoft.Json.Linq;
using TMPro;
using UnityEngine;
using UnityEngine.UI;

namespace ModListPresets
{
	public sealed partial class PresetPanel : MonoBehaviour
	{
		private ModsScreen screen;

		private GameObject launcher;

		private PresetModal modal;

		private RectTransform panel;

		private RectTransform toolbar;

		private RectTransform filterBar;

		private RectTransform rows;

		private LocText status;

		private LocText summary;

		private KInputTextField searchInput;

		private KScrollRect scroll;

		private KButton buttonTemplate;

		private KButton libraryTab;

		private KButton currentTab;

		private KButton applyButton;

		private LocText textTemplate;

		private GameObject applyFooter;

		private GameObject dialogShade;

		private Settings settings = new Settings();

		private PresetLibrary library = new PresetLibrary();

		private Preset selected;

		private string selectedFile;

		private readonly Dictionary<string, bool> previewOverrides = new Dictionary<string, bool>(StringComparer.Ordinal);

		private string view = "library";

		private string search = "";

		private string filter = "all";

		private float refreshAt = -1f;

		private bool scrollToTopOnRender;

		private int scrollToTopFrames;

		private Vector2 lastHostSize = new Vector2(-1f, -1f);

		private static readonly Color PanelColor = new Color(0.18f, 0.17f, 0.245f, 1f);

		private static readonly Color HeaderColor = new Color(0.285f, 0.255f, 0.365f, 1f);

		private static readonly Color SurfaceColor = new Color(0.145f, 0.145f, 0.205f, 1f);

		private static readonly Color RowColor = new Color(0.235f, 0.23f, 0.31f, 1f);

		private static readonly Color InputColor = new Color(0.105f, 0.105f, 0.15f, 1f);

		private static readonly Color TrackColor = new Color(0.09f, 0.09f, 0.13f, 1f);

		private static readonly Color HandleColor = new Color(0.45f, 0.41f, 0.58f, 1f);

		private static readonly Color Ink = new Color(0.93f, 0.93f, 0.96f, 1f);

		private static readonly Color MutedInk = new Color(0.77f, 0.76f, 0.84f, 1f);

		private static readonly Color WarningInk = new Color(1f, 0.72f, 0.36f, 1f);

		private Task<SyncResult> syncTask;

		private CancellationTokenSource syncCancellation;

		private readonly List<SyncIssue> syncIssues = new List<SyncIssue>();

		private volatile string syncProgress;

		private string shownProgress;

		private int syncGeneration;

		private int taskGeneration;

		private KButton syncButton;

		private string CredentialFile
		{
			get
			{
				return Path.Combine(GameBridge.Root, "github-authorization.dat");
			}
		}

		private bool SyncBusy
		{
			get
			{
				if (syncTask != null)
				{
					return !syncTask.IsCompleted;
				}
				return false;
			}
		}

		public void Initialize(ModsScreen owner)
		{
			screen = owner;
			ResolveTemplates();
			if (launcher == null && buttonTemplate != null)
			{
				Transform parent = buttonTemplate.transform.parent;
				KButton kButton = CloneButton(parent, "模组清单", Open, 142f);
				launcher = kButton.gameObject;
				launcher.name = "ModListPresetsButton";
				launcher.transform.SetAsLastSibling();
			}
		}

		public void Close()
		{
			CancelSync();
			library = new PresetLibrary();
			refreshAt = -1f;
			scrollToTopOnRender = false;
			scrollToTopFrames = 0;
			CloseDialog();
			if (modal != null)
			{
				PresetModal presetModal = modal;
				modal = null;
				presetModal.Owner = null;
				presetModal.Deactivate();
			}
			panel = null;
			rows = null;
			scroll = null;
		}

		private void Update()
		{
			PollSync();
			if (refreshAt >= 0f && Time.unscaledTime >= refreshAt && string.IsNullOrEmpty(UnityEngine.Input.compositionString))
			{
				refreshAt = -1f;
				Guard(RenderRows);
			}
			ResizePanel(false);
		}

		private void LateUpdate()
		{
			if (scrollToTopFrames > 0 && !(rows == null) && !(scroll == null))
			{
				Canvas.ForceUpdateCanvases();
				LayoutRebuilder.ForceRebuildLayoutImmediate(rows);
				Canvas.ForceUpdateCanvases();
				scroll.StopMovement();
				scroll.verticalNormalizedPosition = 1f;
				scrollToTopFrames--;
			}
		}

		private void ResolveTemplates()
		{
			if (screen == null)
			{
				return;
			}
			if (buttonTemplate == null)
			{
				FieldInfo field = typeof(ModsScreen).GetField("closeButton", BindingFlags.Instance | BindingFlags.NonPublic);
				if (field != null)
				{
					buttonTemplate = field.GetValue(screen) as KButton;
				}
				if (buttonTemplate == null)
				{
					buttonTemplate = screen.GetComponentsInChildren<KButton>(true).FirstOrDefault();
				}
			}
			if (textTemplate == null)
			{
				FieldInfo field2 = typeof(ModsScreen).GetField("windowTitle", BindingFlags.Instance | BindingFlags.NonPublic);
				if (field2 != null)
				{
					textTemplate = field2.GetValue(screen) as LocText;
				}
				if (textTemplate == null)
				{
					textTemplate = screen.GetComponentsInChildren<LocText>(true).FirstOrDefault();
				}
			}
		}

		private void Guard(System.Action action)
		{
			try
			{
				action();
			}
			catch (Exception ex)
			{
				Say("操作未完成：" + ex.Message, true);
				UnityEngine.Debug.LogWarning("[ModListPresets] " + ex);
			}
		}

		private void Open()
		{
			Close();
			ResolveTemplates();
			if (buttonTemplate == null || textTemplate == null)
			{
				throw new InvalidOperationException("无法取得缺氧原生界面样式，请重新打开模组页面后再试。");
			}
			Directory.CreateDirectory(GameBridge.Library);
			LoadSettings();
			library = new PresetLibrary();
			selected = null;
			comparing = null;
			history = null;
			selectedFile = null;
			previewOverrides.Clear();
			view = "library";
			search = "";
			filter = "all";
			GameObject gameObject = new GameObject("ModListPresetsModal", typeof(RectTransform), typeof(Canvas), typeof(GraphicRaycaster));
			gameObject.SetActive(false);
			gameObject.transform.SetParent(screen.transform, false);
			Stretch(gameObject.GetComponent<RectTransform>());
			Canvas component = gameObject.GetComponent<Canvas>();
			component.overrideSorting = true;
			component.sortingOrder = 32000;
			modal = gameObject.AddComponent<PresetModal>();
			modal.Owner = this;
			BuildPanel(gameObject.transform);
			gameObject.SetActive(true);
			modal.Activate();
			ResizePanel(true);
			RenderToolbar();
			RequestScrollToTop();
			RenderRows();
		}

		private void LoadSettings()
		{
			settings = new Settings();
			string path = Path.Combine(GameBridge.Root, "settings.json");
			if (!File.Exists(path))
			{
				return;
			}
			try
			{
				settings = JsonConvert.DeserializeObject<Settings>(File.ReadAllText(path), PresetCore.JsonSettings) ?? new Settings();
			}
			catch (Exception ex)
			{
				UnityEngine.Debug.LogWarning("[ModListPresets] Settings ignored: " + ex.Message);
			}
		}

		private void BuildPanel(Transform root)
		{
			panel = Box(root, "Panel", PanelColor);
			RectTransform rectTransform = panel;
			RectTransform rectTransform2 = panel;
			Vector2 vector = (panel.pivot = new Vector2(0.5f, 0.5f));
			Vector2 anchorMin = (rectTransform2.anchorMax = vector);
			rectTransform.anchorMin = anchorMin;
			VerticalLayoutGroup verticalLayoutGroup = panel.gameObject.AddComponent<VerticalLayoutGroup>();
			verticalLayoutGroup.padding = new RectOffset(14, 14, 12, 12);
			verticalLayoutGroup.spacing = 8f;
			verticalLayoutGroup.childControlHeight = true;
			verticalLayoutGroup.childForceExpandHeight = false;
			verticalLayoutGroup.childControlWidth = true;
			verticalLayoutGroup.childForceExpandWidth = true;
			RectTransform parent = Row(panel, 46f, HeaderColor);
			Width(Box(parent, "Accent", Accent).gameObject, 5f);
			LocText locText = Label(parent, "模组清单", 0f, 24f);
			locText.fontStyle = FontStyles.Bold;
			Label(parent, GameBridge.ActiveMode == "" ? "原版" : "眼冒金星", 95f, 15f, Mint);
			KButton settingsButton = null;
			settingsButton = CloneButton(parent, "设置...", delegate
			{
				ShowSettingsMenu(settingsButton);
			}, 88f);
			CloneButton(parent, "关闭", Close, 80f);
			RectTransform parent2 = Row(panel, 40f, Color.clear);
			libraryTab = CloneButton(parent2, "清单库", delegate
			{
				SwitchView("library");
			}, 102f);
			historyTab = CloneButton(parent2,"自动快照",delegate { SwitchView("history"); },112f);
			currentTab = CloneButton(parent2, "当前模组", delegate
			{
				SwitchView("current");
			}, 112f);
			Label(parent2, "", 0f, 14f);
			toolbar = Row(panel, 42f, SurfaceColor);
			filterBar = Row(panel, 38f, Color.clear);
			summary = Label(panel, "", 0f, 15f, MutedInk);
			Height(summary.gameObject, 48f);
			RectTransform rectTransform3 = Box(panel, "List", SurfaceColor);
			LayoutElement layoutElement = rectTransform3.gameObject.AddComponent<LayoutElement>();
			layoutElement.flexibleHeight = 1f;
			layoutElement.minHeight = 130f;
			RectTransform rectTransform4 = Box(rectTransform3, "Viewport", Color.clear);
			Anchor(rectTransform4, Vector2.zero, Vector2.one, new Vector2(5f, 5f), new Vector2(-31f, -5f));
			rectTransform4.gameObject.AddComponent<RectMask2D>();
			RectTransform component = new GameObject("Rows", typeof(RectTransform)).GetComponent<RectTransform>();
			component.SetParent(rectTransform4, false);
			component.anchorMin = new Vector2(0f, 1f);
			component.anchorMax = Vector2.one;
			component.pivot = new Vector2(0.5f, 1f);
			component.sizeDelta = Vector2.zero;
			VerticalLayoutGroup verticalLayoutGroup2 = component.gameObject.AddComponent<VerticalLayoutGroup>();
			verticalLayoutGroup2.spacing = 5f;
			verticalLayoutGroup2.padding = new RectOffset(3, 3, 3, 3);
			verticalLayoutGroup2.childControlHeight = true;
			verticalLayoutGroup2.childForceExpandHeight = false;
			verticalLayoutGroup2.childControlWidth = true;
			verticalLayoutGroup2.childForceExpandWidth = true;
			component.gameObject.AddComponent<ContentSizeFitter>().verticalFit = ContentSizeFitter.FitMode.PreferredSize;
			rows = component;
			RectTransform rectTransform5 = Box(rectTransform3, "Scrollbar", TrackColor);
			Anchor(rectTransform5, new Vector2(1f, 0f), Vector2.one, new Vector2(-23f, 5f), new Vector2(-5f, -5f));
			RectTransform component2 = new GameObject("Sliding Area", typeof(RectTransform)).GetComponent<RectTransform>();
			component2.SetParent(rectTransform5, false);
			Anchor(component2, Vector2.zero, Vector2.one, new Vector2(2f, 2f), new Vector2(-2f, -2f));
			RectTransform rectTransform6 = Box(component2, "Handle", HandleColor);
			Stretch(rectTransform6);
			Scrollbar scrollbar = rectTransform5.gameObject.AddComponent<Scrollbar>();
			scrollbar.handleRect = rectTransform6;
			scrollbar.targetGraphic = rectTransform6.GetComponent<KImage>();
			scrollbar.direction = Scrollbar.Direction.BottomToTop;
			rectTransform5.gameObject.AddComponent<MinimumScrollbarHandle>().MinimumPixels = 24f;
			scroll = rectTransform3.gameObject.AddComponent<KScrollRect>();
			scroll.horizontal = false;
			scroll.vertical = true;
			scroll.movementType = ScrollRect.MovementType.Clamped;
			scroll.viewport = rectTransform4;
			scroll.content = component;
			scroll.verticalScrollbar = scrollbar;
			scroll.verticalScrollbarVisibility = ScrollRect.ScrollbarVisibility.Permanent;
			scroll.scrollSensitivity = 28f;
			scroll.forceContentMatchWidth = true;
			applyFooter = Row(panel, 44f, Color.clear).gameObject;
			applyButton = CloneButton(applyFooter.transform, "应用清单…", ConfirmApply, 180f);
			Label(applyFooter.transform, "仅修改当前游戏模式；清单管理与 Mod Updater 保持启用。", 0f, 14f, MutedInk);
			status = Label(panel, "清单只记录配置，不包含模组本体；缺失模组会自动跳过。", 0f, 14f, MutedInk);
			Height(status.gameObject, 38f);
		}

		private void ResizePanel(bool force)
		{
			if (panel == null || modal == null)
			{
				return;
			}
			RectTransform rectTransform = modal.transform as RectTransform;
			Vector2 vector = ((rectTransform == null) ? Vector2.zero : rectTransform.rect.size);
			if (vector.x <= 1f || vector.y <= 1f)
			{
				RectTransform rectTransform2 = screen.transform as RectTransform;
				if (rectTransform2 != null)
				{
					vector = rectTransform2.rect.size;
				}
			}
			if (force || !((vector - lastHostSize).sqrMagnitude < 1f))
			{
				lastHostSize = vector;
				// Keep the toolbar and scroll viewport usable under high UI scaling.
                float scale = Mathf.Clamp(Mathf.Min((vector.x-18f)/690f,(vector.y-18f)/540f),0.55f,1f);
                panel.localScale = new Vector3(scale,scale,1f);
                panel.sizeDelta = new Vector2(Mathf.Clamp((vector.x-18f)/scale,690f,960f),Mathf.Clamp((vector.y-18f)/scale,540f,730f));
			}
		}

		private void SwitchView(string next)
		{
			selected = null;
			comparing = null;
			history = null;
			selectedFile = null;
			previewOverrides.Clear();
			view = next;
			search = "";
			filter = "all";
			RequestScrollToTop();
			RenderToolbar();
			RenderRows();
		}

		private void RenderToolbar()
		{
			if (toolbar == null)
			{
				return;
			}
			ClearChildren(toolbar);
			searchInput = null;
			if (view == "history") SnapshotToolbar();
			else if (view == "library")
			{
				searchInput = Input(toolbar, "搜索清单名称", 0f);
				WireSearch(searchInput);
				CloneButton(toolbar, "保存当前", ShowSaveDialog, 112f);
				CloneButton(toolbar, "导入", ShowImportDialog, 86f);
				KButton moreButton = null;
				moreButton = CloneButton(toolbar, "更多...", delegate
				{
					ShowLibraryActions(moreButton);
				}, 92f);
			}
			else if (view == "current")
			{
				searchInput = Input(toolbar, "搜索模组名称 / 工坊 ID", 0f);
				WireSearch(searchInput);
				Label(toolbar, "输入序号后按 Enter 或点“移动”", 250f, 14f, MutedInk);
			}
			else
			{
				CloneButton(toolbar, comparing == null ? "返回清单库" : "返回快照", delegate
				{
					SwitchView(comparing == null ? "library" : "history");
				}, 120f);
				searchInput = Input(toolbar, "在预览中搜索名称 / ID", 0f);
				WireSearch(searchInput);
				KButton actionsButton = null;
				actionsButton = CloneButton(toolbar, "清单操作...", delegate
				{
					ShowPresetActions(actionsButton);
				}, 116f);
			}
			UpdateTabs();
			RenderFilterBar();
			if (applyFooter != null)
			{
				applyFooter.SetActive(view == "preview");
			}
		}

		private void RenderFilterBar()
		{
			if (filterBar == null)
			{
				return;
			}
			ClearChildren(filterBar);
			filterBar.gameObject.SetActive(view != "history");
			if (view == "history") return;
			if (view == "library")
			{
				RenderSyncControls();
				return;
			}
			Label(filterBar, "查看", 42f, 14f, MutedInk);
			KButton filterButton = null;
			filterButton = CloneButton(filterBar, FilterTitle() + "...", delegate
			{
				ShowFilterMenu(filterButton);
			}, 142f);
			Label(filterBar, "", 0f, 14f);
			if (view == "preview")
			{
				Label(filterBar, "应用后状态", 90f, 14f, MutedInk);
				KButton batchButton = null;
				batchButton = CloneButton(filterBar, "批量设置...", delegate
				{
					ShowBatchMenu(batchButton);
				}, 116f);
			}
		}

		private string FilterTitle()
		{
			if (filter == "enabled")
			{
				if (!(view == "current"))
				{
					return "应用后启用";
				}
				return "已启用";
			}
			if (filter == "disabled")
			{
				if (!(view == "current"))
				{
					return "应用后停用";
				}
				return "已停用";
			}
			if (filter == "changes") return "仅看差异";
			if (filter == "missing")
			{
				return "缺失";
			}
			return "全部";
		}

		private void ShowFilterMenu(KButton anchor)
		{
			List<KeyValuePair<string, System.Action>> list = new List<KeyValuePair<string, System.Action>>();
			list.Add(MenuItem(FilterMenuTitle("all", "全部"), delegate
			{
				SetFilter("all");
			}));
			list.Add(MenuItem(FilterMenuTitle("enabled", (view == "current") ? "已启用" : "应用后启用"), delegate
			{
				SetFilter("enabled");
			}));
			list.Add(MenuItem(FilterMenuTitle("disabled", (view == "current") ? "已停用" : "应用后停用"), delegate
			{
				SetFilter("disabled");
			}));
			if (view == "preview")
			{
				list.Add(MenuItem(FilterMenuTitle("changes","仅看差异"),delegate { SetFilter("changes"); }));
				list.Add(MenuItem(FilterMenuTitle("missing", "缺失"), delegate
				{
					SetFilter("missing");
				}));
			}
			ShowMenu(anchor, 164f, list);
		}

		private string FilterMenuTitle(string value, string title)
		{
			if (!(filter == value))
			{
				return title;
			}
			return "✓  " + title;
		}

		private void SetFilter(string value)
		{
			filter = value;
			CloseDialog();
			RequestScrollToTop();
			RenderFilterBar();
			RenderRows();
		}

		private void ShowBatchMenu(KButton anchor)
		{
			List<KeyValuePair<string, System.Action>> list = new List<KeyValuePair<string, System.Action>>();
			list.Add(MenuItem("按清单原状态", delegate
			{
				SetAllPreviewStates(null);
			}));
			list.Add(MenuItem("全部启用", delegate
			{
				SetAllPreviewStates(true);
			}));
			list.Add(MenuItem("全部停用", delegate
			{
				SetAllPreviewStates(false);
			}));
			ShowMenu(anchor, 164f, list);
		}

		private void SetAllPreviewStates(bool? enabled)
		{
			if (selected == null)
			{
				return;
			}
			CloseDialog();
			previewOverrides.Clear();
			if (enabled.HasValue)
			{
				foreach (Mod item in GameBridge.Manager.mods.Where(GameBridge.Installed))
				{
					Entry entry = GameBridge.Describe(item);
					if (!PresetCore.IsRequiredTool(entry))
					{
						previewOverrides[entry.Key] = enabled.Value;
					}
				}
			}
			RenderRows();
			Say((!enabled.HasValue) ? "已恢复清单原状态；尚未修改游戏配置。" : (enabled.Value ? "应用后将启用所有已安装模组。" : "应用后将停用其他模组，清单管理与 Mod Updater 保持启用。"));
		}

		private void WireSearch(KInputTextField field)
		{
			field.text = search;
			field.onValueChanged.AddListener(delegate(string value)
			{
				search = value;
				RequestScrollToTop();
				refreshAt = Time.unscaledTime + 0.16f;
			});
		}

		private void UpdateTabs()
		{
			bool isHistory = view == "history" || comparing != null;
			if (historyTab != null && historyTab.bgImage != null) historyTab.bgImage.ColorState = isHistory ? KImage.ColorSelector.Active : KImage.ColorSelector.Inactive;
			if (libraryTab != null && libraryTab.bgImage != null)
			{
				libraryTab.bgImage.ColorState = ((view == "current" || isHistory) ? KImage.ColorSelector.Inactive : KImage.ColorSelector.Active);
			}
			if (currentTab != null && currentTab.bgImage != null)
			{
				currentTab.bgImage.ColorState = ((!(view == "current")) ? KImage.ColorSelector.Inactive : KImage.ColorSelector.Active);
			}
		}

		private void RenderRows()
		{
			if (!(rows == null) && !(scroll == null))
			{
				bool flag = scrollToTopOnRender;
				float verticalNormalizedPosition = (flag ? 1f : scroll.verticalNormalizedPosition);
				ClearChildren(rows);
				if (view == "history") RenderSnapshots();
				else if (view == "library")
				{
					RenderLibrary();
				}
				else if (view == "current")
				{
					RenderCurrent();
				}
				else
				{
					RenderPreview();
				}
				Canvas.ForceUpdateCanvases();
				LayoutRebuilder.ForceRebuildLayoutImmediate(rows);
				Canvas.ForceUpdateCanvases();
				scroll.verticalNormalizedPosition = verticalNormalizedPosition;
				if (flag)
				{
					scrollToTopOnRender = false;
					scrollToTopFrames = 2;
				}
				if (applyFooter != null)
				{
					applyFooter.SetActive(view == "preview");
				}
			}
		}

		private void RequestScrollToTop()
		{
			scrollToTopOnRender = true;
		}

		private void RenderLibrary()
		{
			List<PresetFile> list = library.Load(GameBridge.Library);
			int num = 0;
			summary.text = "清单库   ·   " + list.Count + " 份清单    ·    GitHub 仅同步手动清单。";
			RenderSyncWarnings();
			foreach (PresetFile item in list)
			{
				string path = item.Path;
				Preset preset = item.Preset;
				if (preset == null)
				{
					RectTransform parent = Row(rows, 80f, RowColor);
					Label(parent, "⚠ 无法读取 " + Path.GetFileName(path) + "：" + item.Error, 0f, 14f, WarningInk);
					string brokenFile = path;
					CloneButton(parent, "重命名", delegate
					{
						ShowRenameDialog(brokenFile, "");
					}, 76f);
				}
				else if (Matches(preset.Name))
				{
					num++;
					RectTransform parent2 = Row(rows, 64f, RowColor);
					string text = (string.IsNullOrEmpty(preset.Mode) ? "原版" : "眼冒金星");
					Width(Box(parent2,"Mode",string.IsNullOrEmpty(preset.Mode) ? HandleColor : Mint).gameObject,4f);
					Label(parent2, preset.Name + "\n" + text + " · 启用 " + preset.Mods.Count((Entry m) => m.Enabled) + " / " + preset.Mods.Count + " · " + FormatCreatedUtc(preset.CreatedUtc), 0f, 15f);
					string capturedFile = path;
					CloneButton(parent2, "重命名", delegate
					{
						ShowRenameDialog(capturedFile, preset.Name);
					}, 76f);
					CloneButton(parent2, "预览", delegate
					{
						Preview(PresetCore.Read(capturedFile), capturedFile);
					}, 86f);
				}
			}
			if (list.Count == 0)
			{
				EmptyRow("还没有清单。点击上方“保存当前”，为现在的模组组合起一个名字。");
			}
			else if (num == 0 && list.Any((PresetFile f) => f.Preset != null))
			{
				EmptyRow("没有匹配的清单。");
			}
		}

		private void RenderCurrent()
		{
			List<Mod> mods = GameBridge.Manager.mods;
			summary.text = "当前启用 " + mods.Count((Mod m) => m.IsEnabledForActiveDlc()) + " / " + mods.Count + "    ·    筛选后仍按完整列表的序号移动。";
			int num = 0;
			for (int num2 = 0; num2 < mods.Count; num2++)
			{
				Entry entry = GameBridge.Describe(mods[num2]);
				if (!Matches(entry.Title + " " + entry.Id) || (filter == "enabled" && !entry.Enabled) || (filter == "disabled" && entry.Enabled))
				{
					continue;
				}
				num++;
				RectTransform parent = Row(rows, 58f, RowColor);
				Label(parent,(num2+1).ToString("000"),44f,15f,MutedInk);
                    Label(parent,entry.Enabled ? "启用" : "停用",48f,15f,entry.Enabled ? Mint : MutedInk);
                    Label(parent,entry.Title + "\n" + entry.Platform + " · " + entry.Id,0f,15f,entry.Enabled ? Ink : MutedInk);
				KInputTextField order = Input(parent, "序号", 68f);
				order.characterValidation = TMP_InputField.CharacterValidation.Integer;
				order.characterLimit = 5;
				order.text = (num2 + 1).ToString();
				string key = entry.Key;
				System.Action move = delegate
				{
					int result;
					if (!int.TryParse(order.text, out result))
					{
						throw new InvalidOperationException("请输入有效序号。");
					}
					float verticalNormalizedPosition = scroll.verticalNormalizedPosition;
					GameBridge.Move(key, result - 1, settings.AutoBackup, screen);
					RenderRows();
					scroll.verticalNormalizedPosition = verticalNormalizedPosition;
					Say("顺序已保存，其他模组会自动顺移；离开模组页面后按提示重启。");
				};
				order.onSubmit.AddListener(delegate
				{
					Guard(move);
				});
				CloneButton(parent, "移动", move, 76f);
			}
			if (num == 0)
			{
				EmptyRow("没有匹配的模组。");
			}
		}

		private void RenderPreview()
		{
			if (selected == null)
			{
				SwitchView("library");
				return;
			}
			Dictionary<string, Entry> current = GameBridge.Manager.mods.Where(GameBridge.Installed).Select(GameBridge.Describe).ToDictionary((Entry m) => m.Key);
			Dictionary<string, Entry> target = selected.Mods.ToDictionary((Entry m) => m.Key);
			int num = selected.Mods.Count((Entry e) => !current.ContainsKey(e.Key));
			int num2 = current.Values.Count(delegate(Entry e)
			{
				Entry value2;
				target.TryGetValue(e.Key, out value2);
				return PresetCore.DesiredEnabled(value2, e.Key, previewOverrides, e.StaticId);
			});
			int num3 = current.Count - num2;
			int num4 = current.Values.Count(delegate(Entry e)
			{
				Entry value2;
				target.TryGetValue(e.Key, out value2);
				return !e.Enabled && PresetCore.DesiredEnabled(value2, e.Key, previewOverrides, e.StaticId);
			});
			int num5 = current.Values.Count(delegate(Entry e)
			{
				Entry value2;
				target.TryGetValue(e.Key, out value2);
				return e.Enabled && !PresetCore.DesiredEnabled(value2, e.Key, previewOverrides, e.StaticId);
			});
			int applyChangeCount = num4 + num5;
			bool flag = selected.Mode == GameBridge.ActiveMode;
			string text = ((!flag) ? "【模式不符，不能应用】 " : "");
			var ranks = GameBridge.Manager.mods.Where(GameBridge.Installed).Select(GameBridge.Describe)
				.Where(e=>e.Enabled).Select((e,i)=>new {e.Key,i}).ToDictionary(r=>r.Key,r=>r.i);
			var targetRanks = PresetCore.Ordered(selected,GameBridge.Manager.mods.Where(GameBridge.Installed).Select(GameBridge.Describe).ToList())
				.Where(e=> { Entry saved; target.TryGetValue(e.Key,out saved); return PresetCore.DesiredEnabled(saved,e.Key,previewOverrides,e.StaticId); })
				.Select((e,i)=>new {e.Key,i}).ToDictionary(r=>r.Key,r=>r.i);
			pendingSummary = text + selected.Name + "    ·    应用后启用 " + num2 + "    停用 " + num3 +
				"\n将启用 " + num4 + "    将停用 " + num5 + "    启停变更 " + applyChangeCount + "    缺失 " + num + "    启用顺位变化 " +
				ranks.Count(x=>targetRanks.ContainsKey(x.Key) && targetRanks[x.Key]!=x.Value);
			summary.text = pendingSummary;
			if (applyButton != null)
			{
				applyButton.isInteractable = flag;
			}
			int num6 = 0;
			int num7 = 0;
			foreach (Entry mod in selected.Mods)
			{
				num6++;
				Entry value;
				current.TryGetValue(mod.Key, out value);
				bool flag2 = value != null && PresetCore.DesiredEnabled(mod, mod.Key, previewOverrides, value.StaticId);
				bool moved = ranks.ContainsKey(mod.Key) && targetRanks.ContainsKey(mod.Key) && ranks[mod.Key]!=targetRanks[mod.Key];
				bool versionDiff = value!=null && (value.Version!=mod.Version || (mod.Platform=="Steam" && value.WorkshopVersion!=mod.WorkshopVersion));
				bool binaryDiff = comparing!=null && SnapshotRuntime.BinaryDiff(comparing,mod.Key);
				if (filter=="changes" && value!=null && value.Enabled==flag2 && !versionDiff && !binaryDiff && !moved) continue;
				if (!Matches(mod.Title + " " + mod.Id) || (filter == "enabled" && (value == null || !flag2)) || (filter == "disabled" && (value == null || flag2)) || (filter == "missing" && value != null) || (filter != "all" && filter != "missing" && filter != "changes" && value == null))
				{
					continue;
				}
				num7++;
				string text2 = ((value == null) ? "缺失 · 自动跳过" : "已安装");
				if (value!=null && flag2!=value.Enabled) text2=flag2 ? "将启用" : "将停用";
				if (moved) text2+=" · 顺位 "+(ranks[mod.Key]+1)+" → "+(targetRanks[mod.Key]+1);
				if (binaryDiff) text2+=" · 本地 DLL 已变化";
				if (versionDiff)
				{
					string text3 = text2;
					text2 = text3 + (mod.Version==value.Version ? " · 工坊修订不同" : " · 版本 " + mod.Version + " → " + value.Version);
				}
				RectTransform parent = Row(rows, 64f, RowColor);
				Width(Box(parent,"Change",value==null || (value.Enabled && !flag2) ? WarningInk : (flag2 && !value.Enabled ? Mint : HandleColor)).gameObject,4f);
				Label(parent, num6 + ". " + mod.Title + "\n" + text2 + " · " + mod.Platform + " · " + mod.Id, 0f, 15f, (value == null || (value.Enabled && !flag2)) ? WarningInk : (flag2 && !value.Enabled ? Mint : Ink));
				Entry captured = mod;
				if (value == null)
				{
					Label(parent, "未安装", 94f, 14f, MutedInk);
				}
				else if (PresetCore.IsRequiredTool(value))
				{
					Label(parent, "启用（必需）", 104f, 14f, MutedInk);
				}
				else
				{
					StateButton(parent, flag2, delegate(bool value2)
					{
						previewOverrides[captured.Key] = value2;
						refreshAt = Time.unscaledTime + 0.05f;
					}, 104f);
				}
				if (value != null || !(mod.Platform == "Steam"))
				{
					continue;
				}
				CloneButton(parent, "工坊页面", delegate
				{
					ulong result;
					if (ulong.TryParse(captured.Id, out result))
					{
						Application.OpenURL("https://steamcommunity.com/sharedfiles/filedetails/?id=" + result);
					}
				}, 96f);
			}
			foreach (Entry item in current.Values.Where((Entry e) => !target.ContainsKey(e.Key)))
			{
				if (!Matches(item.Title + " " + item.Id))
				{
					continue;
				}
				bool flag3 = PresetCore.DesiredEnabled(null, item.Key, previewOverrides, item.StaticId);
				if (filter=="changes" && item.Enabled==flag3) continue;
				if ((filter == "enabled" && !flag3) || (filter == "disabled" && flag3) || filter == "missing")
				{
					continue;
				}
				num7++;
				RectTransform parent2 = Row(rows, 58f, RowColor);
				Label(parent2, (item.Enabled && !flag3 ? "将停用 · " : "清单外 · ") + item.Title + "\n已安装 · " + item.Platform + " · " + item.Id, 0f, 14f, item.Enabled && !flag3 ? WarningInk : MutedInk);
				string key = item.Key;
				if (PresetCore.IsRequiredTool(item))
				{
					Label(parent2, "启用（必需）", 104f, 14f, MutedInk);
					continue;
				}
				StateButton(parent2, flag3, delegate(bool value2)
				{
					previewOverrides[key] = value2;
					refreshAt = Time.unscaledTime + 0.05f;
				}, 104f);
			}
			if (num7 == 0)
			{
				EmptyRow(filter=="changes" && search=="" ? "启停、顺位及已记录的版本均无差异。" : "没有匹配的预览项。");
			}
		}

		private void Preview(Preset preset, string sourceFile = null, Snapshot snapshot = null)
		{
			comparing = snapshot;
			selected = preset;
			selectedFile = sourceFile;
			previewOverrides.Clear();
			view = "preview";
			search = "";
			filter = comparing == null ? "all" : "changes";
			RequestScrollToTop();
			RenderToolbar();
			RenderRows();
		}

		private void PreviewBackup()
		{
			if (!File.Exists(GameBridge.BackupFile))
			{
				throw new IOException("还没有备份。开启自动备份后，应用清单或调整顺序时会保留上一份配置。");
			}
			Preview(PresetCore.Read(GameBridge.BackupFile));
		}

		private void ApplyPreview()
		{
			if (view != "preview" || selected == null)
			{
				throw new InvalidOperationException("请先预览一份清单。");
			}
			GameBridge.Apply(selected, previewOverrides, settings.AutoBackup, screen);
			SwitchView("current");
			Say("清单已应用。离开模组页面后，请按游戏提示重启。");
		}

		private void ExportSelected()
		{
			if (selected == null)
			{
				throw new InvalidOperationException("请先预览一份清单。");
			}
			string text = PresetCore.NewFile(GameBridge.ExportFolder);
			PresetCore.WriteJson(text, selected);
			OpenFolder(GameBridge.ExportFolder);
			Say("已导出：" + text);
		}

		private void ShowLibraryActions(KButton anchor)
		{
			List<KeyValuePair<string, System.Action>> list = new List<KeyValuePair<string, System.Action>>();
			list.Add(MenuItem("重新读取清单库", delegate
			{
				CloseDialog();
				library.Invalidate();
				RenderRows();
				Say("已重新读取清单库。");
			}));
			list.Add(MenuItem("上一份备份", delegate
			{
				CloseDialog();
				PreviewBackup();
			}));
			list.Add(MenuItem("打开清单文件夹", delegate
			{
				CloseDialog();
				OpenFolder(GameBridge.Library);
			}));
			ShowMenu(anchor, 184f, list);
		}

		private void ShowPresetActions(KButton anchor)
		{
			if (selected == null)
			{
				throw new InvalidOperationException("请先预览一份清单。");
			}
			bool flag = PresetCore.IsManagedPresetFile(GameBridge.Library, selectedFile);
			List<KeyValuePair<string, System.Action>> list = new List<KeyValuePair<string, System.Action>>();
			list.Add(MenuItem("导出副本", delegate
			{
				CloseDialog();
				ExportSelected();
			}));
			if (flag)
			{
				list.Add(MenuItem("删除清单…", delegate
				{
					ShowDeleteConfirmation(anchor);
				}));
			}
			ShowMenu(anchor, 148f, list);
		}

		private void ShowDeleteConfirmation(KButton anchor)
		{
			if (selected == null || !PresetCore.IsManagedPresetFile(GameBridge.Library, selectedFile))
			{
				throw new InvalidOperationException("这不是清单库中的文件，不能删除。");
			}
			string name = selected.Name;
			ShowAnchoredCard(anchor, 360f, 126f, delegate(RectTransform body)
			{
				Label(body, "删除“" + name + "”？\n不会修改当前游戏模组。", 0f, 14f, WarningInk);
				RectTransform parent = Row(body, 40f, Color.clear);
				CloneButton(parent, "取消", CloseDialogAction, 88f);
				CloneButton(parent, "删除", DeleteSelectedPreset, 88f);
			});
		}

		private void DeleteSelectedPreset()
		{
			RequireSyncIdle();
			if (!PresetCore.IsManagedPresetFile(GameBridge.Library, selectedFile))
			{
				throw new InvalidOperationException("只能删除清单库中的 JSON 文件。");
			}
			string text = ((selected == null) ? Path.GetFileNameWithoutExtension(selectedFile) : selected.Name);
			PresetCore.DeleteManagedPreset(GameBridge.Library, selectedFile);
			CloseDialog();
			SwitchView("library");
			Say("已删除清单：" + text);
		}

		private void ShowSaveDialog()
		{
			RequireSyncIdle();
			ShowDialog("保存当前清单", 205f, delegate(RectTransform body)
			{
				Label(body, "名称", 0f, 14f, MutedInk);
				KInputTextField name = Input(body, "例如：水生地图稳定版", 0f);
				RectTransform parent = Row(body, 40f, Color.clear);
				CloneButton(parent, "取消", CloseDialogAction, 88f);
				CloneButton(parent, "保存", delegate
				{
					Preset preset = GameBridge.Capture(name.text.Trim());
					string text = PresetCore.NewFile(GameBridge.Library);
					PresetCore.Validate(preset);
					PresetCore.WriteJson(text, preset);
					CloseDialog();
					Preview(preset, text);
					Say("清单已保存并选中；不会覆盖同名清单。");
				}, 88f);
			});
		}

		private void ShowImportDialog()
		{
			RequireSyncIdle();
			ShowDialog("导入清单", 225f, delegate(RectTransform body)
			{
				Label(body, "选择 JSON 文件，或粘贴完整路径", 0f, 14f, MutedInk);
				KInputTextField path = Input(body, "D:\\...\\preset.json", 0f);
				RectTransform parent = Row(body, 40f, Color.clear);
				CloneButton(parent, "取消", CloseDialogAction, 82f);
				CloneButton(parent, "选择文件", delegate
				{
					string text = NativeFiles.PickJson(GameBridge.Library);
					if (!string.IsNullOrEmpty(text))
					{
						path.text = text;
					}
				}, 104f);
				CloneButton(parent, "导入并预览", delegate
				{
					Preset preset = PresetCore.Read(path.text.Trim().Trim(new char[1] { '"' }));
					string text = PresetCore.NewFile(GameBridge.Library);
					PresetCore.WriteJson(text, preset);
					CloseDialog();
					Preview(preset, text);
					Say("已导入；尚未修改启用状态。确认预览后再应用。");
				}, 122f);
			});
		}

		private void ShowSettingsMenu(KButton anchor)
		{
			List<KeyValuePair<string, System.Action>> list = new List<KeyValuePair<string, System.Action>>();
			list.Add(MenuItem((settings.AutoSnapshots ? "✓ " : "□ ") + "进档自动快照", ToggleSnapshots));
			list.Add(MenuItem((settings.AutoBackup ? "✓ " : "□ ") + "操作前备份", delegate
			{
				Settings data = new Settings
				{
					AutoSnapshots = settings.AutoSnapshots, AutoBackup = !settings.AutoBackup,
					GitHubRepository = settings.GitHubRepository
				};
				PresetCore.WriteJson(Path.Combine(GameBridge.Root, "settings.json"), data);
				settings = data;
				CloseDialog();
				Say(settings.AutoBackup ? "自动备份已开启，只保留上一次操作前的配置。" : "自动备份已关闭，已有备份会保留。");
			}));
			list.Add(MenuItem("GitHub 同步设置", ShowGitHubSettings));
			ShowMenu(anchor, 184f, list);
		}

		private void CloseDialogAction()
		{
			CloseDialog();
		}

		private KeyValuePair<string, System.Action> MenuItem(string title, System.Action action)
		{
			return new KeyValuePair<string, System.Action>(title, action);
		}

		private void ShowMenu(KButton anchor, float width, IList<KeyValuePair<string, System.Action>> items)
		{
			float height = 10f + (float)items.Count * 38f;
			ShowAnchoredCard(anchor, width, height, delegate(RectTransform card)
			{
				foreach (KeyValuePair<string, System.Action> item in items)
				{
					CloneButton(card, item.Key, item.Value, 0f);
				}
			});
		}

		private void ShowAnchoredCard(KButton anchor, float width, float height, Action<RectTransform> build)
		{
			CloseDialog();
			if (!(modal == null) && !(anchor == null))
			{
				dialogShade = Box(modal.transform, "PopupLayer", new Color(0f, 0f, 0f, 0f)).gameObject;
				Stretch(dialogShade.GetComponent<RectTransform>());
				dialogShade.transform.SetAsLastSibling();
				Button button = dialogShade.AddComponent<Button>();
				button.transition = Selectable.Transition.None;
				button.targetGraphic = null;
				button.onClick.AddListener(delegate
				{
					CloseDialog();
				});
				RectTransform rectTransform = Box(dialogShade.transform, "Popup", HeaderColor);
				Vector2 anchorMin = (rectTransform.anchorMax = new Vector2(0.5f, 0.5f));
				rectTransform.anchorMin = anchorMin;
				rectTransform.pivot = new Vector2(1f, 1f);
				rectTransform.sizeDelta = new Vector2(width, height);
				VerticalLayoutGroup verticalLayoutGroup = rectTransform.gameObject.AddComponent<VerticalLayoutGroup>();
				verticalLayoutGroup.padding = new RectOffset(5, 5, 5, 5);
				verticalLayoutGroup.spacing = 4f;
				verticalLayoutGroup.childControlHeight = true;
				verticalLayoutGroup.childForceExpandHeight = false;
				verticalLayoutGroup.childControlWidth = true;
				verticalLayoutGroup.childForceExpandWidth = true;
				build(rectTransform);
				Canvas.ForceUpdateCanvases();
				Vector3[] array = new Vector3[4];
				(anchor.transform as RectTransform).GetWorldCorners(array);
				rectTransform.position = array[3] + new Vector3(0f, -4f, 0f);
			}
		}

		private void ShowDialog(string title, float height, Action<RectTransform> build)
		{
			CloseDialog();
			dialogShade = Box(modal.transform, "DialogShade", new Color(0f, 0f, 0f, 0.62f)).gameObject;
			Stretch(dialogShade.GetComponent<RectTransform>());
			dialogShade.transform.SetAsLastSibling();
			RectTransform rectTransform = Box(dialogShade.transform, title, HeaderColor);
			Vector2 vector = (rectTransform.pivot = new Vector2(0.5f, 0.5f));
			Vector2 anchorMin = (rectTransform.anchorMax = vector);
			rectTransform.anchorMin = anchorMin;
			rectTransform.sizeDelta = new Vector2(480f, height);
            if(lastHostSize.x>0 && lastHostSize.y>0) {
                float scale=Mathf.Clamp(Mathf.Min((lastHostSize.x-16f)/480f,(lastHostSize.y-16f)/height),.5f,1f);
                rectTransform.localScale=new Vector3(scale,scale,1f);
            }
			VerticalLayoutGroup verticalLayoutGroup = rectTransform.gameObject.AddComponent<VerticalLayoutGroup>();
			verticalLayoutGroup.padding = new RectOffset(14, 14, 12, 12);
			verticalLayoutGroup.spacing = 8f;
			verticalLayoutGroup.childControlHeight = true;
			verticalLayoutGroup.childForceExpandHeight = false;
			verticalLayoutGroup.childControlWidth = true;
			verticalLayoutGroup.childForceExpandWidth = true;
			LocText locText = Label(rectTransform, title, 0f, 20f);
			locText.fontStyle = FontStyles.Bold;
			Height(locText.gameObject, 30f);
			build(rectTransform);
		}

		internal bool CloseDialog()
		{
			if (dialogShade == null)
			{
				return false;
			}
			dialogShade.SetActive(false);
            UnityEngine.Object.Destroy(dialogShade);
			dialogShade = null;
			return true;
		}

		internal void ModalClosed(PresetModal source)
		{
			if (!(modal != source))
			{
				CancelSync();
				library = new PresetLibrary();
				modal = null;
				dialogShade = null;
				panel = null;
				rows = null;
				scroll = null;
				refreshAt = -1f;
				scrollToTopOnRender = false;
				scrollToTopFrames = 0;
			}
		}

		private void Say(string message)
		{
			Say(message, false);
		}

		private void Say(string message, bool warning)
		{
			if (status != null)
			{
				status.text = message;
				status.color = (warning ? WarningInk : MutedInk);
			}
		}

		private bool Matches(string value)
		{
			if (!string.IsNullOrEmpty(search))
			{
				return (value ?? "").IndexOf(search, StringComparison.OrdinalIgnoreCase) >= 0;
			}
			return true;
		}

		private static string FormatCreatedUtc(string value)
		{
			System.DateTime result;
			if (!System.DateTime.TryParse(value, CultureInfo.InvariantCulture, DateTimeStyles.AdjustToUniversal | DateTimeStyles.AssumeUniversal, out result))
			{
				return "时间未知";
			}
			return result.ToLocalTime().ToString("yyyy-MM-dd HH:mm", CultureInfo.InvariantCulture);
		}

		private void EmptyRow(string message)
		{
			LocText locText = Label(Row(rows, 66f, RowColor), message, 0f, 16f, MutedInk);
			locText.alignment = TextAlignmentOptions.Center;
		}

		private static void OpenFolder(string folder)
		{
			Directory.CreateDirectory(folder);
			ProcessStartInfo processStartInfo = new ProcessStartInfo();
			processStartInfo.FileName = folder;
			processStartInfo.UseShellExecute = true;
			Process.Start(processStartInfo);
		}

		private RectTransform Box(Transform parent, string name, Color color)
		{
			GameObject gameObject = new GameObject(name, typeof(RectTransform), typeof(KImage));
			gameObject.transform.SetParent(parent, false);
			KImage component = gameObject.GetComponent<KImage>();
			component.colorStyleSetting = null;
			component.color = color;
			return gameObject.GetComponent<RectTransform>();
		}

		private RectTransform Row(Transform parent, float height, Color color)
		{
			RectTransform rectTransform = Box(parent, "Row", color);
			Height(rectTransform.gameObject, height);
			HorizontalLayoutGroup horizontalLayoutGroup = rectTransform.gameObject.AddComponent<HorizontalLayoutGroup>();
			horizontalLayoutGroup.spacing = 8f;
			horizontalLayoutGroup.padding = new RectOffset(8, 8, 4, 4);
			horizontalLayoutGroup.childAlignment = TextAnchor.MiddleLeft;
			horizontalLayoutGroup.childControlHeight = true;
			horizontalLayoutGroup.childForceExpandHeight = true;
			horizontalLayoutGroup.childControlWidth = true;
			horizontalLayoutGroup.childForceExpandWidth = false;
			return rectTransform;
		}

		private LocText Label(Transform parent, string value, float width, float size)
		{
			return Label(parent, value, width, size, Ink);
		}

		private LocText Label(Transform parent, string value, float width, float size, Color color)
		{
			GameObject gameObject = new GameObject("Label", typeof(RectTransform));
			gameObject.SetActive(false);
			gameObject.transform.SetParent(parent, false);
			LocText locText = gameObject.AddComponent<LocText>();
			locText.key = "";
			locText.allowOverride = true;
			locText.textStyleSetting = null;
			locText.font = textTemplate.font;
			locText.fontSharedMaterial = textTemplate.fontSharedMaterial;
			locText.fontSize = size;
			locText.color = color;
			locText.alignment = TextAlignmentOptions.MidlineLeft;
			locText.textWrappingMode = TextWrappingModes.Normal;
			locText.overflowMode = TextOverflowModes.Ellipsis;
			locText.raycastTarget = false;
			locText.richText = false;
			locText.text = value;
			Width(gameObject, width);
			gameObject.SetActive(true);
			return locText;
		}

		private KButton CloneButton(Transform parent, string title, System.Action action, float width)
		{
			GameObject gameObject = UnityEngine.Object.Instantiate(buttonTemplate.gameObject, parent, false);
			gameObject.name = title;
			KButton component = gameObject.GetComponent<KButton>();
			component.ClearOnClick();
			component.ClearOnPointerEvents();
			component.onClick += delegate
			{
				Guard(action);
			};
			ToolTip component2 = gameObject.GetComponent<ToolTip>();
			if (component2 != null)
			{
				component2.toolTip = "";
			}
			LocText locText = gameObject.GetComponentsInChildren<LocText>(true).FirstOrDefault();
			if (locText != null)
			{
				locText.key = "";
				locText.text = title;
				locText.fontSize = Mathf.Min(locText.fontSize, 16f);
				locText.alignment = TextAlignmentOptions.Center;
			}
			Width(gameObject, width);
			Height(gameObject, 34f);
			return component;
		}

		private KInputTextField Input(Transform parent, string placeholder, float width)
		{
			RectTransform rectTransform = Box(parent, "Input", InputColor);
			rectTransform.gameObject.SetActive(false);
			Width(rectTransform.gameObject, width);
			Height(rectTransform.gameObject, 34f);
			RectTransform component = new GameObject("Text Area", typeof(RectTransform), typeof(RectMask2D)).GetComponent<RectTransform>();
			component.SetParent(rectTransform, false);
			Anchor(component, Vector2.zero, Vector2.one, new Vector2(10f, 2f), new Vector2(-10f, -2f));
			LocText locText = Label(component, "", 0f, 15f);
			Stretch(locText.rectTransform);
			locText.textWrappingMode = TextWrappingModes.NoWrap;
			locText.overflowMode = TextOverflowModes.ScrollRect;
			LocText locText2 = Label(component, placeholder, 0f, 15f, MutedInk);
			Stretch(locText2.rectTransform);
			locText2.textWrappingMode = TextWrappingModes.NoWrap;
			KInputTextField kInputTextField = rectTransform.gameObject.AddComponent<KInputTextField>();
			kInputTextField.textViewport = component;
			kInputTextField.textComponent = locText;
			kInputTextField.placeholder = locText2;
			kInputTextField.targetGraphic = rectTransform.GetComponent<KImage>();
			kInputTextField.lineType = TMP_InputField.LineType.SingleLine;
			kInputTextField.richText = false;
			kInputTextField.customCaretColor = true;
			kInputTextField.caretColor = Ink;
			rectTransform.gameObject.SetActive(true);
			return kInputTextField;
		}

		private void Check(Transform parent, string title, bool value, Action<bool> action, float width)
		{
			KButton button = null;
			button = CloneButton(parent, (value ? "✓  " : "□  ") + title, delegate
			{
				value = !value;
				action(value);
				LocText locText = button.GetComponentsInChildren<LocText>(true).FirstOrDefault();
				if (locText != null)
				{
					locText.text = (value ? "✓  " : "□  ") + title;
				}
			}, width);
		}

		private void StateButton(Transform parent, bool value, Action<bool> action, float width)
		{
			KButton button = null;
			button = CloneButton(parent, value ? "✓  启用" : "停用", delegate
			{
				value = !value;
				action(value);
				LocText locText = button.GetComponentsInChildren<LocText>(true).FirstOrDefault();
				if (locText != null)
				{
					locText.text = (value ? "✓  启用" : "停用");
				}
				if (button.bgImage != null)
				{
					button.bgImage.ColorState = ((!value) ? KImage.ColorSelector.Inactive : KImage.ColorSelector.Active);
				}
			}, width);
			if (button.bgImage != null)
			{
				button.bgImage.ColorState = ((!value) ? KImage.ColorSelector.Inactive : KImage.ColorSelector.Active);
			}
		}

		private static void ClearChildren(Transform parent)
		{
			if (!(parent == null))
			{
				for (int num = parent.childCount - 1; num >= 0; num--)
				{
					GameObject gameObject = parent.GetChild(num).gameObject;
					gameObject.SetActive(false);
					UnityEngine.Object.Destroy(gameObject);
				}
			}
		}

		private static void Width(GameObject go, float width)
		{
			LayoutElement layoutElement = go.GetComponent<LayoutElement>();
			if (layoutElement == null)
			{
				layoutElement = go.AddComponent<LayoutElement>();
			}
			if (width > 0f)
			{
				layoutElement.preferredWidth = width;
				layoutElement.minWidth = width;
				layoutElement.flexibleWidth = 0f;
			}
			else
			{
				layoutElement.minWidth = 40f;
				layoutElement.flexibleWidth = 1f;
			}
		}

		private static void Height(GameObject go, float height)
		{
			LayoutElement layoutElement = go.GetComponent<LayoutElement>();
			if (layoutElement == null)
			{
				layoutElement = go.AddComponent<LayoutElement>();
			}
			layoutElement.minHeight = height;
			layoutElement.preferredHeight = height;
			layoutElement.flexibleHeight = 0f;
		}

		private static void Stretch(RectTransform rect)
		{
			Anchor(rect, Vector2.zero, Vector2.one, Vector2.zero, Vector2.zero);
		}

		private static void Anchor(RectTransform rect, Vector2 min, Vector2 max, Vector2 offsetMin, Vector2 offsetMax)
		{
			rect.anchorMin = min;
			rect.anchorMax = max;
			rect.offsetMin = offsetMin;
			rect.offsetMax = offsetMax;
		}

		private void RequireSyncIdle()
		{
			if (SyncBusy)
			{
				throw new InvalidOperationException("正在同步，请等待完成后再修改清单或设置。");
			}
		}

		private void CancelSync()
		{
			syncGeneration++;
			if (syncCancellation != null)
			{
				syncCancellation.Cancel();
			}
			syncButton = null;
		}

		private void RenderSyncControls()
		{
			CloneButton(filterBar, "清单文件夹", delegate
			{
				OpenFolder(GameBridge.Library);
			}, 112f);
			CloneButton(filterBar, "刷新", RefreshLibrary, 64f);
			syncButton = CloneButton(filterBar, "同步", StartSync, 64f);
			syncButton.isInteractable = !SyncBusy;
			CloneButton(filterBar, "GitHub", ShowGitHubSettings, 82f);
		}

		private void RefreshLibrary()
		{
			CloseDialog();
			syncIssues.Clear();
			library.Invalidate();
			if (view != "library")
			{
				SwitchView("library");
			}
			else
			{
				RenderRows();
			}
			if (!SyncBusy)
			{
				Say("已刷新默认清单文件夹，新放入的清单已显示。");
			}
		}

		private void RenderSyncWarnings()
		{
			foreach (SyncIssue syncIssue in syncIssues)
			{
				RectTransform parent = Row(rows, 88f, RowColor);
				Label(parent, "⚠ " + ((syncIssue.LocalPath == null) ? "GitHub：" : "本地：") + syncIssue.Name + "\n" + syncIssue.Message + "\n文件：" + Path.GetFileName(syncIssue.File), 0f, 14f, WarningInk);
				if (syncIssue.LocalPath != null)
				{
					string path = syncIssue.LocalPath;
					string name = syncIssue.Name;
					CloneButton(parent, "重命名", delegate
					{
						ShowRenameDialog(path, name);
					}, 76f);
				}
			}
		}

		private void ShowRenameDialog(string path, string oldName)
		{
			RequireSyncIdle();
			ShowDialog("重命名清单", 250f, delegate(RectTransform body)
			{
				Label(body, "文件：" + Path.GetFileName(path), 0f, 14f, MutedInk);
				KInputTextField name = Input(body, "输入新的清单名称", 0f);
				name.characterLimit = 100;
				name.text = oldName;
				LocText error = Label(body, "名称不能与其他清单重复。", 0f, 14f, MutedInk);
				Height(error.gameObject, 48f);
				RectTransform parent = Row(body, 40f, Color.clear);
				CloneButton(parent, "取消", CloseDialogAction, 88f);
				System.Action save = delegate
				{
					try
					{
						RequireSyncIdle();
						PresetCore.RenameManagedPreset(GameBridge.Library, path, name.text);
						RefreshLibrary();
						Say("清单名称已保存，可以再次点击同步。");
					}
					catch (Exception ex)
					{
						error.text = ex.Message;
						error.color = WarningInk;
					}
				};
				CloneButton(parent, "保存名称", save, 112f);
				name.onSubmit.AddListener(delegate
				{
					save();
				});
				name.ActivateInputField();
			});
		}

		private void ShowGitHubSettings()
		{
			RequireSyncIdle();
			ShowDialog("GitHub 同步设置", 372f, delegate(RectTransform body)
			{
				Label(body, "仓库地址", 0f, 14f, MutedInk);
				KInputTextField address = Input(body, "https://github.com/用户名/仓库名", 0f);
				address.text = settings.GitHubRepository ?? "";
				Label(body, "授权令牌（首次上传需要，留空保留已保存授权）", 0f, 14f, MutedInk);
				KInputTextField authorization = Input(body, File.Exists(CredentialFile) ? "这台电脑已保存授权" : "粘贴令牌，仅在这台电脑加密保存", 0f);
				authorization.contentType = TMP_InputField.ContentType.Password;
				authorization.characterLimit = 512;
				LocText help = Label(body, "只同步清单文件。分享文件放入默认文件夹后刷新；上传令牌需有该仓库 Contents 读写权限。", 0f, 14f, MutedInk);
				Height(help.gameObject, 66f);
				RectTransform parent = Row(body, 40f, Color.clear);
				CloneButton(parent, "取消", CloseDialogAction, 76f);
				CloneButton(parent, "清除授权", delegate
				{
					RequireSyncIdle();
					TokenVault.Clear(CredentialFile);
					authorization.text = "";
					help.text = "旧授权已清除；需要上传时请粘贴新令牌。";
				}, 102f);
				CloneButton(parent, "保存", delegate
				{
					try
					{
						RequireSyncIdle();
						RepositoryAddress repositoryAddress = RepositoryAddress.Parse(address.text);
						if (!string.IsNullOrWhiteSpace(authorization.text))
						{
							TokenVault.Save(CredentialFile, authorization.text);
						}
						Settings data = new Settings
						{
							AutoSnapshots = settings.AutoSnapshots, AutoBackup = settings.AutoBackup,
							GitHubRepository = repositoryAddress.Url
						};
						PresetCore.WriteJson(Path.Combine(GameBridge.Root, "settings.json"), data);
						settings = data;
						CloseDialog();
						syncIssues.Clear();
						Say("GitHub 仓库已保存，点击同步即可检查并上传、下载清单。");
					}
					catch (Exception ex)
					{
						help.text = ex.Message;
						help.color = WarningInk;
					}
				}, 76f);
				CloneButton(parent, "创建令牌", delegate
				{
					Application.OpenURL("https://github.com/settings/personal-access-tokens/new");
				}, 102f);
			});
		}

		private void StartSync()
		{
			RequireSyncIdle();
			if (string.IsNullOrWhiteSpace(settings.GitHubRepository))
			{
				ShowGitHubSettings();
				return;
			}
			if (syncTask != null)
			{
				PollSync();
			}
			RepositoryAddress address = RepositoryAddress.Parse(settings.GitHubRepository);
			string authorization = TokenVault.Load(CredentialFile);
			string folder = GameBridge.Library;
			syncIssues.Clear();
			CloseDialog();
			library.Invalidate();
			if (view != "library")
			{
				SwitchView("library");
			}
			else
			{
				RenderRows();
			}
			syncProgress = "准备检查清单…";
			shownProgress = null;
			syncCancellation = new CancellationTokenSource();
			CancellationToken cancel = syncCancellation.Token;
			taskGeneration = syncGeneration;
			syncTask = Task.Factory.StartNew(delegate
			{
				GitHubPresetRepository repository = new GitHubPresetRepository(address, new GitHubHttpTransport(authorization));
				return PresetSyncService.Run(folder, repository, authorization.Length > 0, cancel, delegate(string value)
				{
					syncProgress = value;
				});
			}, cancel);
			if (syncButton != null)
			{
				syncButton.isInteractable = false;
			}
			Say(syncProgress);
		}

		private void PollSync()
		{
			if (syncTask == null)
			{
				return;
			}
			if (!syncTask.IsCompleted)
			{
				if (modal != null && taskGeneration == syncGeneration && shownProgress != syncProgress)
				{
					shownProgress = syncProgress;
					Say(shownProgress);
				}
				return;
			}
			Task<SyncResult> task = syncTask;
			syncTask = null;
			syncCancellation.Dispose();
			syncCancellation = null;
			if (task.IsFaulted)
			{
				task.Exception.Handle((Exception ignored) => true);
			}
			if (syncButton != null)
			{
				syncButton.isInteractable = true;
			}
			if (modal == null || taskGeneration != syncGeneration)
			{
				return;
			}
			SyncResult syncResult;
			if (!task.IsCanceled)
			{
				if (!task.IsFaulted)
				{
					syncResult = task.Result;
				}
				else
				{
					SyncResult syncResult2 = new SyncResult();
					syncResult2.Message = "同步未完成，请刷新清单并重新尝试。";
					syncResult = syncResult2;
				}
			}
			else
			{
				SyncResult syncResult3 = new SyncResult();
				syncResult3.Message = "同步已取消。";
				syncResult = syncResult3;
			}
			SyncResult syncResult4 = syncResult;
			syncIssues.Clear();
			syncIssues.AddRange(syncResult4.Issues);
			library.Invalidate();
			RenderRows();
			if (syncButton != null)
			{
				syncButton.isInteractable = true;
			}
			Say(syncResult4.Message, !syncResult4.Success);
		}
	}
	public sealed class MinimumScrollbarHandle : MonoBehaviour
	{
		public float MinimumPixels = 24f;

		private Scrollbar scrollbar;

		private void OnEnable()
		{
			scrollbar = GetComponent<Scrollbar>();
			Canvas.willRenderCanvases += EnforceMinimum;
		}

		private void OnDisable()
		{
			Canvas.willRenderCanvases -= EnforceMinimum;
		}

		private void EnforceMinimum()
		{
			if (!(scrollbar == null) && !(scrollbar.handleRect == null))
			{
				RectTransform rectTransform = scrollbar.handleRect.parent as RectTransform;
				if (!(rectTransform == null) && !(rectTransform.rect.height <= 0f))
				{
					scrollbar.size = Mathf.Max(scrollbar.size, Mathf.Clamp01(MinimumPixels / rectTransform.rect.height));
				}
			}
		}
	}
	public sealed class PresetModal : KModalScreen
	{
		internal PresetPanel Owner;

		public override void OnKeyDown(KButtonEvent e)
		{
			if (!e.Consumed && e.IsAction(global::Action.Escape) && !string.IsNullOrEmpty(UnityEngine.Input.compositionString))
            {
                e.Consumed=true;
                return;
            }
            if (!e.Consumed && e.IsAction(global::Action.Escape) && Owner != null && Owner.CloseDialog())
			{
				e.Consumed = true;
			}
			else
			{
				base.OnKeyDown(e);
			}
		}

		protected override void OnDeactivate()
		{
			base.OnDeactivate();
			PresetPanel owner = Owner;
			Owner = null;
			if (owner != null)
			{
				owner.ModalClosed(this);
			}
		}
	}
}
