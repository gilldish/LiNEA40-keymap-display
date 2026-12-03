using System;
using System.Collections.Generic;
using System.IO;
using System.Net.Http;
using System.Reflection;
using Newtonsoft.Json;
using System.Threading.Tasks;
using System.Windows.Forms;

namespace LiNEA40KeymapDisplay
{
    // ---------- JSON model (matches definition/LiNEA40-keymap.json) ----------

    public sealed class DefinitionRoot
    {
        [JsonProperty("generated_at")] public string GeneratedAt { get; set; }
        [JsonProperty("source")] public DefinitionSource Source { get; set; }
        [JsonProperty("layout")] public DefinitionLayout Layout { get; set; }
        [JsonProperty("layers")] public List<DefinitionLayer> Layers { get; set; }
    }

    public sealed class DefinitionSource
    {
        [JsonProperty("repo")] public string Repo { get; set; }
        [JsonProperty("file")] public string File { get; set; }
        [JsonProperty("commit")] public string Commit { get; set; }
    }

    public sealed class DefinitionLayout
    {
        [JsonProperty("keys")] public List<LayoutKeyDef> Keys { get; set; }
        [JsonProperty("encoders")] public List<LayoutEncoderDef> Encoders { get; set; }
        [JsonProperty("trackball")] public LayoutPointDef Trackball { get; set; }
    }

    public sealed class LayoutKeyDef
    {
        [JsonProperty("pos")] public int Pos { get; set; }
        [JsonProperty("half")] public string Half { get; set; }
        [JsonProperty("x")] public double X { get; set; }
        [JsonProperty("y")] public double Y { get; set; }
        [JsonProperty("w")] public double W { get; set; }
        [JsonProperty("h")] public double H { get; set; }
    }

    public sealed class LayoutEncoderDef
    {
        [JsonProperty("id")] public string Id { get; set; }
        [JsonProperty("x")] public double X { get; set; }
        [JsonProperty("y")] public double Y { get; set; }
    }

    public sealed class LayoutPointDef
    {
        [JsonProperty("x")] public double X { get; set; }
        [JsonProperty("y")] public double Y { get; set; }
    }

    public sealed class DefinitionLayer
    {
        [JsonProperty("index")] public int Index { get; set; }
        [JsonProperty("name")] public string Name { get; set; }
        [JsonProperty("keys")] public List<LayerKeyDef> Keys { get; set; }
        [JsonProperty("encoder_left")] public EncoderRoleDef EncoderLeft { get; set; }
        [JsonProperty("trackball")] public TrackballRoleDef Trackball { get; set; }

        [JsonIgnore] public Dictionary<int, LayerKeyDef> KeysByPos { get; set; }
    }

    public sealed class LayerKeyDef
    {
        [JsonProperty("pos")] public int Pos { get; set; }
        [JsonProperty("kind")] public string Kind { get; set; }
        [JsonProperty("label")] public string Label { get; set; }
        [JsonProperty("sub")] public string Sub { get; set; }
        [JsonProperty("tap")] public string Tap { get; set; }
        [JsonProperty("hold")] public string Hold { get; set; }
        [JsonProperty("layer")] public int? Layer { get; set; }
    }

    public sealed class EncoderRoleDef
    {
        [JsonProperty("cw")] public string Cw { get; set; }
        [JsonProperty("ccw")] public string Ccw { get; set; }
        [JsonProperty("role")] public string Role { get; set; }
    }

    public sealed class TrackballRoleDef
    {
        [JsonProperty("role")] public string Role { get; set; }
        [JsonProperty("label")] public string Label { get; set; }
    }

    // ---------- Loaded definition wrapper ----------

    public sealed class KeymapDefinition
    {
        public const string FileName = "LiNEA40-keymap.json";
        public const string UpdateUrl =
            "https://raw.githubusercontent.com/gilldish/LiNEA40-keymap-display/main/definition/LiNEA40-keymap.json";

        public DefinitionRoot Root { get; private set; }
        public string Origin { get; private set; }          // where it was loaded from
        public string LoadedPath { get; private set; }      // file path, or null when embedded

        public DateTimeOffset? GeneratedAt
        {
            get
            {
                if (Root != null && DateTimeOffset.TryParse(Root.GeneratedAt, out var dto))
                {
                    return dto;
                }
                return null;
            }
        }

        public string Commit => Root?.Source?.Commit ?? "(不明)";

        public string GeneratedAtText
        {
            get
            {
                var g = GeneratedAt;
                return g.HasValue ? g.Value.ToLocalTime().ToString("yyyy/MM/dd HH:mm:ss") : "(不明)";
            }
        }

        public DefinitionLayer GetLayer(int index)
        {
            if (Root?.Layers == null)
            {
                return null;
            }
            foreach (var layer in Root.Layers)
            {
                if (layer.Index == index)
                {
                    return layer;
                }
            }
            // Fall back to positional access if the index is not present.
            if (index >= 0 && index < Root.Layers.Count)
            {
                return Root.Layers[index];
            }
            return Root.Layers.Count > 0 ? Root.Layers[0] : null;
        }

        private static KeymapDefinition Parse(string json, string origin, string path)
        {
            var root = JsonConvert.DeserializeObject<DefinitionRoot>(json);
            if (root == null || root.Layers == null || root.Layout == null)
            {
                throw new InvalidDataException("定義ファイルの形式が正しくありません。");
            }
            foreach (var layer in root.Layers)
            {
                layer.KeysByPos = new Dictionary<int, LayerKeyDef>();
                if (layer.Keys != null)
                {
                    foreach (var k in layer.Keys)
                    {
                        layer.KeysByPos[k.Pos] = k;
                    }
                }
            }
            return new KeymapDefinition { Root = root, Origin = origin, LoadedPath = path };
        }

        /// <summary>
        /// Load priority: path recorded in settings (last update target) &gt; exe-folder
        /// file &gt; %AppData% file &gt; embedded resource.
        /// </summary>
        public static KeymapDefinition Load(AppSettings settings)
        {
            var candidates = new List<string>();
            if (!string.IsNullOrEmpty(settings?.DefinitionPath))
            {
                candidates.Add(settings.DefinitionPath);
            }
            candidates.Add(Path.Combine(AppDomain.CurrentDomain.BaseDirectory, FileName));
            candidates.Add(Path.Combine(SettingsStore.AppDataDir, FileName));

            foreach (var path in candidates)
            {
                try
                {
                    if (File.Exists(path))
                    {
                        return Parse(File.ReadAllText(path),
                            path.StartsWith(SettingsStore.AppDataDir, StringComparison.OrdinalIgnoreCase)
                                ? "AppData のファイル"
                                : "exe フォルダのファイル",
                            path);
                    }
                }
                catch
                {
                    // Corrupt file: fall through to the next candidate.
                }
            }

            var asm = Assembly.GetExecutingAssembly();
            using (var stream = asm.GetManifestResourceStream("LiNEA40KeymapDisplay.LiNEA40-keymap.json"))
            {
                if (stream == null)
                {
                    throw new InvalidOperationException("埋め込み定義が見つかりません。");
                }
                using (var reader = new StreamReader(stream))
                {
                    return Parse(reader.ReadToEnd(), "内蔵定義", null);
                }
            }
        }

        public enum UpdateOutcome
        {
            Updated,
            NoUpdate,
            Error,
        }

        public sealed class UpdateResult
        {
            public UpdateOutcome Outcome;
            public string Message;
            public KeymapDefinition NewDefinition; // non-null when Outcome == Updated
        }

        /// <summary>
        /// Manual update (route A): fetch the definition from GitHub, compare
        /// generated_at / source commit, and save only when newer. The caller is
        /// responsible for always surfacing <see cref="UpdateResult.Message"/>.
        /// </summary>
        public async Task<UpdateResult> CheckUpdateAsync(AppSettings settings)
        {
            string json;
            try
            {
                using (var http = new HttpClient { Timeout = TimeSpan.FromSeconds(20) })
                {
                    http.DefaultRequestHeaders.UserAgent.ParseAdd("LiNEA40KeymapDisplay/0.4");
                    json = await http.GetStringAsync(UpdateUrl);
                }
            }
            catch (Exception ex)
            {
                return new UpdateResult
                {
                    Outcome = UpdateOutcome.Error,
                    Message = "定義ファイルの取得に失敗しました。\n" + ex.Message,
                };
            }

            KeymapDefinition remote;
            try
            {
                remote = Parse(json, "ダウンロードしたファイル", null);
            }
            catch (Exception ex)
            {
                return new UpdateResult
                {
                    Outcome = UpdateOutcome.Error,
                    Message = "取得した定義ファイルの解析に失敗しました。\n" + ex.Message,
                };
            }

            var remoteGen = remote.GeneratedAt;
            var localGen = GeneratedAt;
            bool isNewer = remoteGen.HasValue && localGen.HasValue
                ? remoteGen.Value > localGen.Value
                : !string.Equals(remote.Root.GeneratedAt, Root.GeneratedAt, StringComparison.Ordinal);
            bool sameVersion = string.Equals(remote.Root.GeneratedAt, Root.GeneratedAt, StringComparison.Ordinal)
                               && string.Equals(remote.Commit, Commit, StringComparison.Ordinal);

            if (sameVersion)
            {
                return new UpdateResult
                {
                    Outcome = UpdateOutcome.NoUpdate,
                    Message = $"更新はありません（現在の定義が最新です）。\n生成日時: {GeneratedAtText} / 元コミット: {Commit}",
                };
            }
            if (!isNewer)
            {
                return new UpdateResult
                {
                    Outcome = UpdateOutcome.NoUpdate,
                    Message = $"更新はありません（手元の定義の方が新しいか同じです）。\n現在の生成日時: {GeneratedAtText} / 元コミット: {Commit}\nリモートの生成日時: {remote.GeneratedAtText} / 元コミット: {remote.Commit}",
                };
            }

            // Save: prefer the exe folder, fall back to %AppData%.
            string savedPath = null;
            var exePath = Path.Combine(AppDomain.CurrentDomain.BaseDirectory, FileName);
            try
            {
                File.WriteAllText(exePath, json);
                savedPath = exePath;
            }
            catch
            {
                try
                {
                    Directory.CreateDirectory(SettingsStore.AppDataDir);
                    savedPath = Path.Combine(SettingsStore.AppDataDir, FileName);
                    File.WriteAllText(savedPath, json);
                }
                catch (Exception ex)
                {
                    return new UpdateResult
                    {
                        Outcome = UpdateOutcome.Error,
                        Message = "定義ファイルの保存に失敗しました。\n" + ex.Message,
                    };
                }
            }

            settings.DefinitionPath = savedPath;
            settings.Save();

            var loaded = Parse(json, "更新したファイル", savedPath);
            return new UpdateResult
            {
                Outcome = UpdateOutcome.Updated,
                Message = $"定義を更新しました。\n新しい生成日時: {loaded.GeneratedAtText} / 元コミット: {loaded.Commit}",
                NewDefinition = loaded,
            };
        }
    }
}
