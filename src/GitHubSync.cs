using System;
using System.Collections.Generic;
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
using Newtonsoft.Json;
using Newtonsoft.Json.Linq;

namespace ModListPresets
{
	public interface IGitHubTransport { JObject Send(string method, string relativePath, object body, CancellationToken cancel); }
	public sealed class GitHubApiException : Exception
	{
		public readonly int Status;

		public readonly WebExceptionStatus? NetworkStatus;

		public readonly bool IsEmptyRepository;

		public GitHubApiException(int status, string message, WebExceptionStatus? networkStatus = null, bool isEmptyRepository = false)
			: base(message)
		{
			Status = status;
			NetworkStatus = networkStatus;
			IsEmptyRepository = isEmptyRepository;
		}
	}
	public static class GitHubErrorClassifier
	{
		public static bool IsEmptyRepository(int status, string json)
		{
			if (status != 409 || string.IsNullOrEmpty(json) || json.Length > 8192)
			{
				return false;
			}
			try
			{
				using (JsonTextReader jsonTextReader = new JsonTextReader(new StringReader(json)))
				{
					jsonTextReader.MaxDepth = 8;
					JObject jObject = JObject.Load(jsonTextReader);
					if (jsonTextReader.Read())
					{
						return false;
					}
					return string.Equals((string)jObject["message"], "Git Repository is empty.", StringComparison.OrdinalIgnoreCase);
				}
			}
			catch
			{
				return false;
			}
		}

		public static bool ReadEmptyRepository(int status, Stream stream, CancellationToken cancel)
		{
			if (status != 409 || stream == null)
			{
				return false;
			}
			using (MemoryStream memoryStream = new MemoryStream())
			{
				byte[] array = new byte[512];
				int num;
				while ((num = stream.Read(array, 0, array.Length)) > 0)
				{
					cancel.ThrowIfCancellationRequested();
					if (memoryStream.Length + num > 8192)
					{
						return false;
					}
					memoryStream.Write(array, 0, num);
				}
				return IsEmptyRepository(status, Encoding.UTF8.GetString(memoryStream.ToArray()));
			}
		}

		public static string Operation(string method, string path)
		{
			switch (method)
			{
			case "PUT":
				return "初始化清单仓库";
			case "PATCH":
				return "更新仓库默认分支";
			case "POST":
				if (path.EndsWith("/git/trees"))
				{
					return "上传清单文件";
				}
				break;
			}
			if (method == "POST" && path.EndsWith("/git/commits"))
			{
				return "保存清单提交";
			}
			if (path.Contains("/git/ref/"))
			{
				return "读取仓库默认分支";
			}
			if (path.Contains("/git/blobs/"))
			{
				return "读取远端清单";
			}
			return "读取 GitHub 仓库";
		}
	}
	public sealed class GitHubHttpTransport : IGitHubTransport
	{
		private readonly string token;

		public GitHubHttpTransport(string authorization)
		{
			token = authorization ?? "";
		}

		public JObject Send(string method, string relativePath, object body, CancellationToken cancel)
		{
			cancel.ThrowIfCancellationRequested();
			if (!relativePath.StartsWith("/repos/", StringComparison.Ordinal) || relativePath.Contains("/../") || relativePath.Contains("/./") || relativePath.Contains("\\") || relativePath.Contains("#"))
			{
				throw new InvalidDataException("GitHub 请求地址无效。");
			}
			ServicePointManager.SecurityProtocol |= SecurityProtocolType.Tls12;
			HttpWebRequest httpWebRequest = (HttpWebRequest)WebRequest.Create("https://api.github.com" + relativePath);
			httpWebRequest.Method = method;
			httpWebRequest.AllowAutoRedirect = false;
			httpWebRequest.UserAgent = "ModListPresets/1.6.0";
			httpWebRequest.Accept = "application/vnd.github+json";
			httpWebRequest.Headers["X-GitHub-Api-Version"] = "2026-03-10";
			httpWebRequest.Timeout = 15000;
			httpWebRequest.ReadWriteTimeout = 15000;
			if (token.Length > 0)
			{
				httpWebRequest.Headers["Authorization"] = "Bearer " + token;
			}
			using (cancel.Register(httpWebRequest.Abort))
			{
				try
				{
					if (body != null)
					{
						byte[] bytes = Encoding.UTF8.GetBytes(JsonConvert.SerializeObject(body));
						httpWebRequest.ContentType = "application/json; charset=utf-8";
						httpWebRequest.ContentLength = bytes.Length;
						using (Stream stream = httpWebRequest.GetRequestStream())
						{
							stream.Write(bytes, 0, bytes.Length);
						}
					}
					using (HttpWebResponse httpWebResponse = (HttpWebResponse)httpWebRequest.GetResponse())
					{
						if (httpWebResponse.StatusCode >= HttpStatusCode.MultipleChoices)
						{
							throw new GitHubApiException((int)httpWebResponse.StatusCode, "GitHub 返回了跳转，请检查仓库地址。");
						}
						using (Stream stream2 = httpWebResponse.GetResponseStream())
						{
							using (MemoryStream memoryStream = new MemoryStream())
							{
								byte[] array = new byte[8192];
								int num;
								while ((num = stream2.Read(array, 0, array.Length)) > 0)
								{
									cancel.ThrowIfCancellationRequested();
									if (memoryStream.Length + num > 8388608)
									{
										throw new InvalidDataException("GitHub 响应过大，请整理清单仓库后重试。");
									}
									memoryStream.Write(array, 0, num);
								}
								using (JsonTextReader jsonTextReader = new JsonTextReader(new StringReader(Encoding.UTF8.GetString(memoryStream.ToArray()))))
								{
									jsonTextReader.MaxDepth = 30;
									return JObject.Load(jsonTextReader);
								}
							}
						}
					}
				}
				catch (WebException ex)
				{
					cancel.ThrowIfCancellationRequested();
					HttpWebResponse httpWebResponse2 = ex.Response as HttpWebResponse;
					int num2 = (int)((httpWebResponse2 != null) ? httpWebResponse2.StatusCode : ((HttpStatusCode)0));
					bool isEmptyRepository = false;
					if (httpWebResponse2 != null)
					{
						try
						{
							if (num2 == 409)
							{
								using (Stream stream3 = httpWebResponse2.GetResponseStream())
								{
									isEmptyRepository = GitHubErrorClassifier.ReadEmptyRepository(num2, stream3, cancel);
								}
							}
						}
						catch (OperationCanceledException)
						{
							throw;
						}
						catch
						{
						}
						finally
						{
							httpWebResponse2.Dispose();
						}
					}
					string text = ((num2 == 401) ? "GitHub 授权已失效，请在 GitHub 设置中更换令牌。" : ((num2 == 403 || num2 == 429) ? "GitHub 权限不足或请求额度已用完，请检查仓库写入权限或稍后重试。" : ((num2 == 404) ? "仓库或文件不存在，或当前授权无权访问，请检查 GitHub 设置。" : ((num2 == 409) ? "远端状态在检查后发生变化，请重新同步。" : ((num2 == 422) ? "GitHub 拒绝了本次请求，请将这个提示反馈以便检查上传要求或仓库规则。" : ((num2 >= 500) ? "GitHub 暂时无法使用，请稍后重试。" : "无法连接 GitHub 或请求超时，请检查网络后重试。"))))));
					throw new GitHubApiException(num2, GitHubErrorClassifier.Operation(method, relativePath) + "失败" + ((num2 == 0) ? "：" : ("（HTTP " + num2 + "）：")) + text, ex.Status, isEmptyRepository);
				}
			}
		}
	}
	public interface IPresetRepository
	{
		RepositorySnapshot Load(CancellationToken cancel, Action<string> progress);

		void Publish(RepositorySnapshot basis, IList<SyncDocument> uploads, CancellationToken cancel);
	}
	public sealed class GitHubPresetRepository : IPresetRepository
	{
		private readonly IGitHubTransport http;

		private readonly string root;

		public GitHubPresetRepository(RepositoryAddress address, IGitHubTransport transport)
		{
			root = "/repos/" + Uri.EscapeDataString(address.Owner) + "/" + Uri.EscapeDataString(address.Name);
			http = transport;
		}

		private JObject Request(string method, string path, object body, CancellationToken cancel)
		{
			return http.Send(method, root + path, body, cancel);
		}

		private static string Sha(JToken value)
		{
			string text = (string)value;
			if (!Regex.IsMatch(text ?? "", "^[a-fA-F0-9]{40}$"))
			{
				throw new InvalidDataException("GitHub 返回无效的版本标识。");
			}
			return text;
		}

		private static string BranchPath(string branch)
		{
			return string.Join("/", branch.Split(new char[1] { '/' }).Select(Uri.EscapeDataString));
		}

		private string GetHead(string branch, CancellationToken cancel)
		{
			return Sha(Request("GET", "/git/ref/heads/" + BranchPath(branch), null, cancel)["object"]["sha"]);
		}

		private JObject GetTree(string tree, CancellationToken cancel)
		{
			JObject jObject = Request("GET", "/git/trees/" + tree, null, cancel);
			if ((bool?)jObject["truncated"] == true || !(jObject["tree"] is JArray))
			{
				throw new InvalidDataException("GitHub 文件列表不完整，请整理清单仓库后重试。");
			}
			return jObject;
		}

		public RepositorySnapshot Load(CancellationToken cancel, Action<string> progress)
		{
			JObject jObject = Request("GET", "", null, cancel);
			string text = (string)jObject["default_branch"];
			if (string.IsNullOrWhiteSpace(text) || text.Length > 256 || text.Any(char.IsControl))
			{
				throw new InvalidDataException("仓库没有可用的默认分支。");
			}
			RepositorySnapshot repositorySnapshot = new RepositorySnapshot();
			repositorySnapshot.Branch = text;
			RepositorySnapshot repositorySnapshot2 = repositorySnapshot;
			try
			{
				repositorySnapshot2.Head = GetHead(text, cancel);
			}
			catch (GitHubApiException ex)
			{
				if ((ex.Status == 404 && (long?)jObject["size"] == 0) || (ex.Status == 409 && ex.IsEmptyRepository))
				{
					return repositorySnapshot2;
				}
				throw;
			}
			repositorySnapshot2.Tree = Sha(Request("GET", "/git/commits/" + repositorySnapshot2.Head, null, cancel)["tree"]["sha"]);
			JToken jToken = GetTree(repositorySnapshot2.Tree, cancel)["tree"].FirstOrDefault((JToken p) => (string)p["path"] == "presets");
			if (jToken == null)
			{
				return repositorySnapshot2;
			}
			if ((string)jToken["type"] != "tree")
			{
				throw new InvalidDataException("仓库里的 presets 必须是文件夹，请先修复该路径。");
			}
			JToken jToken2 = GetTree(Sha(jToken["sha"]), cancel)["tree"];
			foreach (JToken item in (IEnumerable<JToken>)jToken2)
			{
				repositorySnapshot2.OccupiedPaths.Add("presets/" + (string)item["path"]);
			}
			foreach (JToken item2 in jToken2.Where((JToken p) => (string)p["type"] == "tree" && string.Equals(Path.GetExtension((string)p["path"]), ".json", StringComparison.OrdinalIgnoreCase)))
			{
				repositorySnapshot2.Issues.Add(new SyncIssue
				{
					Name = (string)item2["path"],
					File = "presets/" + (string)item2["path"],
					Message = "这个 JSON 路径实际是文件夹，请修复远端路径后再同步。"
				});
			}
			List<JToken> list = jToken2.Where((JToken p) => (string)p["type"] != "tree" && string.Equals(Path.GetExtension((string)p["path"]), ".json", StringComparison.OrdinalIgnoreCase)).ToList();
			if (list.Count > 500)
			{
				throw new InvalidDataException("远端超过 500 份清单，请先整理仓库。");
			}
			long num = 0L;
			for (int num2 = 0; num2 < list.Count; num2++)
			{
				cancel.ThrowIfCancellationRequested();
				string text2 = "presets/" + (string)list[num2]["path"];
				progress("读取 GitHub 清单 " + (num2 + 1) + " / " + list.Count + "…");
				Preset preset = null;
				try
				{
					if ((string)list[num2]["type"] != "blob" || (string)list[num2]["mode"] == "120000" || (string)list[num2]["path"] == null || ((string)list[num2]["path"]).IndexOfAny(new char[2] { '/', '\\' }) >= 0)
					{
						throw new InvalidDataException("请使用直接放在 presets 文件夹中的 JSON 清单，不使用链接。");
					}
					if ((long?)list[num2]["size"] > 4194304)
					{
						throw new InvalidDataException("文件超过 4 MB。");
					}
					JObject jObject2 = Request("GET", "/git/blobs/" + Sha(list[num2]["sha"]), null, cancel);
					string text3 = (string)jObject2["content"];
					if ((string)jObject2["encoding"] != "base64" || text3 == null || text3.Length > 6291456)
					{
						throw new InvalidDataException("文件编码无效或过大。");
					}
					byte[] array = Convert.FromBase64String(text3);
					num += array.Length;
					if (array.Length > 4194304 || num > 33554432)
					{
						throw new InvalidDataException("清单文件或总大小超过限制。");
					}
					preset = JsonConvert.DeserializeObject<Preset>(new UTF8Encoding(false, true).GetString(array).TrimStart(new char[1] { '\ufeff' }), PresetCore.JsonSettings);
					PresetCore.Validate(preset);
					SyncPlanner.NameKey(preset.Name);
					repositorySnapshot2.Documents.Add(new SyncDocument
					{
						Path = text2,
						Preset = preset
					});
				}
				catch (OperationCanceledException)
				{
					throw;
				}
				catch (GitHubApiException)
				{
					throw;
				}
				catch (Exception ex4)
				{
					repositorySnapshot2.Issues.Add(new SyncIssue
					{
						Name = PresetSyncService.IssueName(preset, text2),
						File = text2,
						Message = "GitHub 清单无法读取：" + ex4.Message + " 请修复远端文件后重试。"
					});
				}
			}
			return repositorySnapshot2;
		}

		public void Publish(RepositorySnapshot basis, IList<SyncDocument> uploads, CancellationToken cancel)
		{
			if (uploads.Count == 0)
			{
				return;
			}
			if (basis.Issues.Count > 0 || uploads.Any((SyncDocument d) => basis.OccupiedPaths.Contains(SyncPlanner.RemoteFile(d.Preset.Name))))
			{
				throw new InvalidOperationException("GitHub 对应路径已占用或存在无效清单，请处理警告后重新同步。");
			}
			if (basis.Head == null)
			{
				JObject jObject = Request("PUT", "/contents/presets/.gitkeep", new
				{
					message = "Initialize Mod List Presets folder",
					content = Convert.ToBase64String(Encoding.UTF8.GetBytes("Mod List Presets\n"))
				}, cancel);
				string text = Sha(jObject["commit"]["sha"]);
				JObject jObject2 = Request("GET", "/git/commits/" + text, null, cancel);
				JArray jArray = jObject2["parents"] as JArray;
				if (jArray == null || jArray.Count != 0)
				{
					throw new IOException("GitHub 仓库在初始化期间发生变化，请重新同步检查冲突。");
				}
				basis.Head = text;
				basis.Tree = Sha(jObject2["tree"]["sha"]);
			}
			if (GetHead(basis.Branch, cancel) != basis.Head)
			{
				throw new IOException("GitHub 清单在检查后发生变化，请重新同步。");
			}
			var tree = uploads.Select((SyncDocument d) => new
			{
				path = SyncPlanner.RemoteFile(d.Preset.Name),
				mode = "100644",
				type = "blob",
				content = JsonConvert.SerializeObject(d.Preset, Formatting.Indented, PresetCore.JsonSettings)
			}).ToArray();
			string tree2 = Sha(Request("POST", "/git/trees", new
			{
				base_tree = basis.Tree,
				tree = tree
			}, cancel)["sha"]);
			string text2 = Sha(Request("POST", "/git/commits", new
			{
				message = "Sync Mod List Presets (" + uploads.Count + " lists)",
				tree = tree2,
				parents = new string[1] { basis.Head }
			}, cancel)["sha"]);
			try
			{
				try
				{
					JObject jObject3 = Request("PATCH", "/git/refs/heads/" + BranchPath(basis.Branch), new
					{
						sha = text2,
						force = false
					}, cancel);
					if (Sha(jObject3["object"]["sha"]) != text2)
					{
						throw new IOException("GitHub 没有确认上传，请重新同步检查结果。");
					}
				}
				catch (GitHubApiException ex)
				{
					if (ex.Status != 0 && ex.Status < 500)
					{
						throw;
					}
					if (GetHead(basis.Branch, cancel) != text2)
					{
						throw;
					}
				}
			}
			catch (OperationCanceledException)
			{
				throw new IOException("上传请求已取消，GitHub 可能已收到清单；请再次同步检查结果。");
			}
		}
	}
	public sealed class SyncDocument
	{
		public string Path;

		public Preset Preset;
	}
	public sealed class SyncIssue
	{
		public string Name;

		public string File;

		public string Message;

		public string LocalPath;
	}
	public sealed class SyncPlan
	{
		public readonly List<SyncIssue> Issues = new List<SyncIssue>();

		public readonly List<SyncDocument> Uploads = new List<SyncDocument>();

		public readonly List<SyncDocument> Downloads = new List<SyncDocument>();

		public int Unchanged;
	}
	public static class SyncPlanner
	{
		public static string NameKey(string name)
		{
			return (name ?? "").Trim().Normalize().ToUpperInvariant();
		}

		public static string Fingerprint(Preset p)
		{
			return JsonConvert.SerializeObject(new { p.Schema, p.Mode, p.GameVersion, p.Mods }, PresetCore.JsonSettings);
		}

		public static string RemoteFile(string name)
		{
			using (SHA256 sHA = SHA256.Create())
			{
				return "presets/" + BitConverter.ToString(sHA.ComputeHash(Encoding.UTF8.GetBytes(NameKey(name)))).Replace("-", "").ToLowerInvariant() + ".json";
			}
		}

		private static Dictionary<string, SyncDocument> Index(IList<SyncDocument> source, bool isLocal, SyncPlan plan)
		{
			Dictionary<string, SyncDocument> dictionary = new Dictionary<string, SyncDocument>(StringComparer.Ordinal);
			foreach (IGrouping<string, SyncDocument> item in from d in source
				group d by NameKey(d.Preset.Name))
			{
				List<SyncDocument> list = item.ToList();
				if (list.Select((SyncDocument d) => Fingerprint(d.Preset)).Distinct(StringComparer.Ordinal).Count() > 1)
				{
					foreach (SyncDocument item2 in list)
					{
						plan.Issues.Add(new SyncIssue
						{
							Name = item2.Preset.Name,
							File = item2.Path,
							LocalPath = (isLocal ? item2.Path : null),
							Message = (isLocal ? "本地" : "远端") + "同名清单内容不同，请修改名称后再同步。"
						});
					}
				}
				else
				{
					dictionary.Add(item.Key, list[0]);
				}
			}
			return dictionary;
		}

		public static SyncPlan Build(IList<SyncDocument> local, IList<SyncDocument> remote)
		{
			SyncPlan syncPlan = new SyncPlan();
			Dictionary<string, SyncDocument> dictionary = Index(local, true, syncPlan);
			Dictionary<string, SyncDocument> dictionary2 = Index(remote, false, syncPlan);
			foreach (KeyValuePair<string, SyncDocument> item in dictionary)
			{
				SyncDocument value;
				if (!dictionary2.TryGetValue(item.Key, out value))
				{
					syncPlan.Uploads.Add(item.Value);
					continue;
				}
				if (Fingerprint(item.Value.Preset) == Fingerprint(value.Preset))
				{
					syncPlan.Unchanged++;
					continue;
				}
				syncPlan.Issues.Add(new SyncIssue
				{
					Name = item.Value.Preset.Name,
					File = item.Value.Path,
					LocalPath = item.Value.Path,
					Message = "与 GitHub 中的同名清单内容不同，请修改本地清单名称后再同步。"
				});
			}
			foreach (KeyValuePair<string, SyncDocument> item2 in dictionary2)
			{
				if (!dictionary.ContainsKey(item2.Key))
				{
					syncPlan.Downloads.Add(item2.Value);
				}
			}
			HashSet<string> hashSet = new HashSet<string>(remote.Select((SyncDocument d) => d.Path), StringComparer.Ordinal);
			foreach (SyncDocument upload in syncPlan.Uploads)
			{
				if (hashSet.Contains(RemoteFile(upload.Preset.Name)))
				{
					syncPlan.Issues.Add(new SyncIssue
					{
						Name = upload.Preset.Name,
						File = upload.Path,
						LocalPath = upload.Path,
						Message = "远端对应文件已用于另一清单，请修改名称后再同步。"
					});
				}
			}
			if (syncPlan.Issues.Count > 0)
			{
				syncPlan.Uploads.Clear();
				syncPlan.Downloads.Clear();
			}
			return syncPlan;
		}
	}
	public sealed class RepositoryAddress
	{
		public string Owner;

		public string Name;

		public string Slug
		{
			get
			{
				return Owner + "/" + Name;
			}
		}

		public string Url
		{
			get
			{
				return "https://github.com/" + Slug;
			}
		}

		public static RepositoryAddress Parse(string input)
		{
			string text = (input ?? "").Trim().TrimEnd(new char[1] { '/' });
			if (text.StartsWith("https://github.com/", StringComparison.OrdinalIgnoreCase))
			{
				text = text.Substring(19);
			}
			if (text.EndsWith(".git", StringComparison.OrdinalIgnoreCase))
			{
				text = text.Substring(0, text.Length - 4);
			}
			if (!Regex.IsMatch(text, "^[A-Za-z0-9](?:[A-Za-z0-9-]{0,38})/[A-Za-z0-9_.-]{1,100}$") || text.EndsWith("/.") || text.EndsWith("/.."))
			{
				throw new InvalidDataException("请填写 GitHub 仓库地址，例如 https://github.com/用户名/仓库名。");
			}
			string[] array = text.Split(new char[1] { '/' });
			RepositoryAddress repositoryAddress = new RepositoryAddress();
			repositoryAddress.Owner = array[0];
			repositoryAddress.Name = array[1];
			return repositoryAddress;
		}
	}
	public sealed class RepositorySnapshot
	{
		public string Branch;

		public string Head;

		public string Tree;

		public readonly List<SyncDocument> Documents = new List<SyncDocument>();

		public readonly List<SyncIssue> Issues = new List<SyncIssue>();

		public readonly HashSet<string> OccupiedPaths = new HashSet<string>(StringComparer.Ordinal);
	}
	public sealed class SyncResult
	{
		public bool Success;

		public int Uploaded;

		public int Downloaded;

		public int Unchanged;

		public string Message;

		public readonly List<SyncIssue> Issues = new List<SyncIssue>();
	}
	public static class PresetSyncService
	{
		public const int MaxPresets = 500;

		public const long MaxTotalBytes = 33554432L;

		private static Dictionary<string, byte[]> ReadLocal(string folder, List<SyncDocument> documents, List<SyncIssue> issues)
		{
			Dictionary<string, byte[]> dictionary = new Dictionary<string, byte[]>(StringComparer.OrdinalIgnoreCase);
			string[] array = (from f in Directory.GetFiles(folder)
				where string.Equals(Path.GetExtension(f), ".json", StringComparison.OrdinalIgnoreCase)
				orderby f
				select f).ToArray();
			if (array.Length > 500)
			{
				throw new InvalidDataException("清单超过 500 份，请整理默认清单文件夹后再同步。");
			}
			long num = 0L;
			string[] array2 = array;
			foreach (string text in array2)
			{
				Preset preset = null;
				try
				{
					if ((File.GetAttributes(text) & FileAttributes.ReparsePoint) != 0)
					{
						throw new InvalidDataException("请把实际清单文件放入默认文件夹，不使用链接。");
					}
					if (new FileInfo(text).Length > 4194304)
					{
						throw new InvalidDataException("文件超过 4 MB。");
					}
					byte[] array3 = File.ReadAllBytes(text);
					num += array3.Length;
					if (num > 33554432)
					{
						throw new InvalidDataException("清单总大小超过 32 MB。");
					}
					dictionary.Add(text, array3);
					if (array3.Length > 4194304)
					{
						throw new InvalidDataException("文件超过 4 MB。");
					}
					preset = JsonConvert.DeserializeObject<Preset>(new UTF8Encoding(false, true).GetString(array3).TrimStart(new char[1] { '\ufeff' }), PresetCore.JsonSettings);
					PresetCore.Validate(preset);
					SyncPlanner.NameKey(preset.Name);
					documents.Add(new SyncDocument
					{
						Path = text,
						Preset = preset
					});
				}
				catch (Exception ex)
				{
					issues.Add(new SyncIssue
					{
						Name = IssueName(preset, text),
						File = text,
						LocalPath = text,
						Message = "无法读取：" + ex.Message
					});
				}
			}
			return dictionary;
		}

		internal static string IssueName(Preset preset, string file)
		{
			if (preset == null || string.IsNullOrWhiteSpace(preset.Name) || preset.Name.Length > 100 || preset.Name.Any(char.IsControl))
			{
				return Path.GetFileName(file);
			}
			return preset.Name;
		}

		private static void CheckUnchanged(string folder, Dictionary<string, byte[]> initial)
		{
			string[] array = (from f in Directory.GetFiles(folder)
				where string.Equals(Path.GetExtension(f), ".json", StringComparison.OrdinalIgnoreCase)
				select f).ToArray();
			if (array.Length != initial.Count || array.Any((string f) => !initial.ContainsKey(f) || !File.ReadAllBytes(f).SequenceEqual(initial[f])))
			{
				throw new IOException("默认文件夹在同步期间发生变化，请刷新清单后重新同步。");
			}
		}

		public static SyncResult Run(string folder, IPresetRepository repository, bool canUpload, CancellationToken cancel, Action<string> progress)
		{
			SyncResult syncResult = new SyncResult();
			string fullPath = Path.GetFullPath(folder);
			Directory.CreateDirectory(fullPath);
			string path = Path.Combine(Path.GetDirectoryName(fullPath), ".github-sync.lock");
			List<KeyValuePair<string, string>> list = new List<KeyValuePair<string, string>>();
			try
			{
				using (new FileStream(path, FileMode.OpenOrCreate, FileAccess.ReadWrite, FileShare.None))
				{
					cancel.ThrowIfCancellationRequested();
					progress("检查默认文件夹中的清单…");
					List<SyncDocument> list2 = new List<SyncDocument>();
					Dictionary<string, byte[]> initial = ReadLocal(fullPath, list2, syncResult.Issues);
					if (syncResult.Issues.Count > 0)
					{
						syncResult.Message = "发现无效清单，请先处理下方警告。";
						return syncResult;
					}
					SyncPlan syncPlan = SyncPlanner.Build(list2, new SyncDocument[0]);
					if (syncPlan.Issues.Count > 0)
					{
						syncResult.Issues.AddRange(syncPlan.Issues);
						syncResult.Message = "本地清单名称冲突，请修改名称后再同步。";
						return syncResult;
					}
					progress("读取 GitHub 清单并检查冲突…");
					RepositorySnapshot repositorySnapshot = repository.Load(cancel, progress);
					syncResult.Issues.AddRange(repositorySnapshot.Issues);
					SyncPlan syncPlan2 = SyncPlanner.Build(list2, repositorySnapshot.Documents);
					syncResult.Issues.AddRange(syncPlan2.Issues);
					foreach (SyncDocument upload in syncPlan2.Uploads)
					{
						if (repositorySnapshot.OccupiedPaths.Contains(SyncPlanner.RemoteFile(upload.Preset.Name)))
						{
							syncResult.Issues.Add(new SyncIssue
							{
								Name = upload.Preset.Name,
								File = upload.Path,
								LocalPath = upload.Path,
								Message = "GitHub 对应路径已被其他文件或目录使用，请修改名称后再同步。"
							});
						}
					}
					if (syncResult.Issues.Count > 0)
					{
						syncResult.Message = "同步已停止，请处理下方警告后再试。";
						return syncResult;
					}
					if (syncPlan2.Uploads.Count > 0 && !canUpload)
					{
						throw new InvalidOperationException("有本地清单需要上传，请在 GitHub 设置中保存有仓库写入权限的授权令牌。");
					}
					cancel.ThrowIfCancellationRequested();
					CheckUnchanged(fullPath, initial);
					foreach (SyncDocument download in syncPlan2.Downloads)
					{
						cancel.ThrowIfCancellationRequested();
						string text = Path.Combine(fullPath, ".github-" + Guid.NewGuid().ToString("N") + ".tmp");
						string value = PresetCore.NewFile(fullPath);
						list.Add(new KeyValuePair<string, string>(text, value));
						PresetCore.WriteJson(text, download.Preset);
					}
					CheckUnchanged(fullPath, initial);
					cancel.ThrowIfCancellationRequested();
					if (syncPlan2.Uploads.Count > 0)
					{
						progress("上传 " + syncPlan2.Uploads.Count + " 份清单…");
						repository.Publish(repositorySnapshot, syncPlan2.Uploads, cancel);
						syncResult.Uploaded = syncPlan2.Uploads.Count;
					}
					cancel.ThrowIfCancellationRequested();
					CheckUnchanged(fullPath, initial);
					progress("保存下载的清单…");
					foreach (KeyValuePair<string, string> item in list)
					{
						cancel.ThrowIfCancellationRequested();
						File.Move(item.Key, item.Value);
						syncResult.Downloaded++;
					}
					syncResult.Unchanged = syncPlan2.Unchanged;
					syncResult.Success = true;
					syncResult.Message = "同步完成：上传 " + syncResult.Uploaded + "，下载 " + syncResult.Downloaded + "，相同 " + syncResult.Unchanged + "。";
					return syncResult;
				}
			}
			catch (OperationCanceledException)
			{
				syncResult.Message = "同步已取消" + ((syncResult.Uploaded > 0) ? ("；GitHub 已收到 " + syncResult.Uploaded + " 份清单。") : "。");
				return syncResult;
			}
			catch (Exception ex2)
			{
				syncResult.Message = "同步未完成：" + ex2.Message + ((syncResult.Uploaded > 0 || syncResult.Downloaded > 0) ? (" 已上传 " + syncResult.Uploaded + "、已下载 " + syncResult.Downloaded + "；再次同步会检查现有内容。") : "");
				return syncResult;
			}
			finally
			{
				foreach (KeyValuePair<string, string> item2 in list)
				{
					if (File.Exists(item2.Key))
					{
						File.Delete(item2.Key);
					}
				}
			}
		}
	}
	public static class TokenVault
	{
		private static readonly byte[] Entropy = Encoding.UTF8.GetBytes("ModListPresets.GitHub.v1");

		public static string Load(string file)
		{
			if (!File.Exists(file))
			{
				return "";
			}
			try
			{
				return Encoding.UTF8.GetString(ProtectedData.Unprotect(File.ReadAllBytes(file), Entropy, DataProtectionScope.CurrentUser));
			}
			catch
			{
				throw new InvalidOperationException("无法读取这台电脑的 GitHub 授权，请清除旧授权并重新输入令牌。");
			}
		}

		public static void Save(string file, string token)
		{
			token = (token ?? "").Trim();
			if (token.Length == 0 || token.Length > 512 || token.Any(char.IsWhiteSpace))
			{
				throw new InvalidOperationException("授权令牌格式无效，请重新粘贴完整令牌。");
			}
			Directory.CreateDirectory(Path.GetDirectoryName(file));
			byte[] bytes = ProtectedData.Protect(Encoding.UTF8.GetBytes(token), Entropy, DataProtectionScope.CurrentUser);
			string text = file + "." + Guid.NewGuid().ToString("N") + ".tmp";
			try
			{
				File.WriteAllBytes(text, bytes);
				if (File.Exists(file))
				{
					File.Replace(text, file, null);
				}
				else
				{
					File.Move(text, file);
				}
			}
			finally
			{
				if (File.Exists(text))
				{
					File.Delete(text);
				}
			}
		}

		public static void Clear(string file)
		{
			if (File.Exists(file))
			{
				File.Delete(file);
			}
		}
	}
}
