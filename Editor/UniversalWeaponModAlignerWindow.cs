#if UNITY_EDITOR
using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Text;
using UnityEditor;
using UnityEngine;
using UniversalWeaponModFramework;

/// <summary>
/// Universal Scene-View editor tool for aligning 3D weapon attachment sockets, configuring
/// per-weapon / per-slot individual attachment allow/deny rules (Harmony), hidden meshes,
/// and per-attachment micro-offsets across ALL weapons in ATOM RPG (Vanilla, DLC, and any Mod).
/// Open via: Game -> Universal Weapon Mod Aligner
/// </summary>
public sealed class UniversalWeaponModAlignerWindow : EditorWindow
{
    private const string PrefKeyGameDataDir = "UWMAligner_GameDataDir";
    private const string PrefKeyModBundles = "UWMAligner_ModBundles";
    private const string PrefKeyExportJsonPath = "UWMAligner_ExportJsonPath";
    private const string DraftJsonPath = "ProjectSettings/UniversalWeaponModAlignerDraft.json";

    private const string WeaponAssetPrefix = "assets/resources/entities/weapon/";
    private const string WeaponModAssetPrefix = "assets/resources/entities/weaponmod/";
    private const string AttachmentModelPrefix = "assets/resources/models/attachments/";

    private static readonly WeaponModType[] EditableSlots =
    {
        WeaponModType.Muzzle,
        WeaponModType.Barrel,
        WeaponModType.Underbarrel,
        WeaponModType.Scope,
        WeaponModType.Grip,
        WeaponModType.Stock,
        WeaponModType.Magazine
    };

    private static readonly string[] SourceFilterLabels =
    {
        "Todas",
        "Vanilla",
        "DLC",
        "Mods",
        "Editadas",
        "Sem Slots"
    };

    private sealed class LoadedBundleEntry
    {
        public string SourceTag;
        public string FilePath;
        public AssetBundle Bundle;
        public bool Owned;
        public bool IsVanilla;
        public bool IsDlc;
    }

    private sealed class DiscoveredWeapon
    {
        public string WeaponId;
        public string SourceTag;
        public bool IsVanilla;
        public bool IsDlc;
        public LoadedBundleEntry ProtoBundle;
        public string ProtoAssetPath;
        public LoadedBundleEntry PrefabBundle;
        public string PrefabAssetPath;

        // Baseline read directly from the loaded WeaponProto & WeaponLink prefab.
        public WeaponProto.AttachmentType OriginalAttachments;
        public WeaponModProto.WeaponFit OriginalWeaponModFits;
        public Dictionary<WeaponModType, UniversalSocketSpec> OriginalSockets =
            new Dictionary<WeaponModType, UniversalSocketSpec>();
        public bool BaselineLoaded;
    }

    private sealed class DiscoveredMod
    {
        public string ModId;
        public WeaponModType ModType;
        public WeaponModProto.WeaponFit WeaponFits;
        public HashSet<string> FitListWeaponIds = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        public bool InstalledVisualIsPrefab;
        public string SourceTag;

        public bool MatchesNaturally(string weaponId, WeaponModProto.WeaponFit weaponFit)
        {
            if (weaponFit != 0 && (WeaponFits & weaponFit) != 0)
            {
                return true;
            }
            if ((WeaponFits & WeaponModProto.WeaponFit.List) != 0 && FitListWeaponIds.Contains(weaponId))
            {
                return true;
            }
            return false;
        }
    }

    private sealed class WorkingWeapon
    {
        public DiscoveredWeapon Discovery;
        public bool Modified;
        public bool Calibrated;
        public string SharedGeometryOf;
        public WeaponProto.AttachmentType Attachments;
        public WeaponModProto.WeaponFit WeaponModFits;
        public Dictionary<WeaponModType, UniversalSocketSpec> Sockets =
            new Dictionary<WeaponModType, UniversalSocketSpec>();
        public Dictionary<WeaponModType, UniversalSlotFilterRule> SlotRules =
            new Dictionary<WeaponModType, UniversalSlotFilterRule>();
        public Dictionary<string, UniversalPerModOffset> PerModOffsets =
            new Dictionary<string, UniversalPerModOffset>(StringComparer.OrdinalIgnoreCase);

        public static string OffsetKey(WeaponModType modType, string modId)
        {
            return ((int)modType).ToString(CultureInfo.InvariantCulture) + ":" + (modId ?? string.Empty).ToLowerInvariant();
        }
    }

    // Configuration paths
    private string _gameDataDir = "";
    private List<string> _modBundlePaths = new List<string>();
    private string _exportJsonPath = "";

    // Loaded bundles & discovery catalogs
    private readonly List<LoadedBundleEntry> _loadedBundles = new List<LoadedBundleEntry>();
    private readonly List<WorkingWeapon> _allWeapons = new List<WorkingWeapon>();
    private readonly Dictionary<string, WorkingWeapon> _weaponsById = new Dictionary<string, WorkingWeapon>(StringComparer.OrdinalIgnoreCase);
    private readonly List<DiscoveredMod> _allMods = new List<DiscoveredMod>();
    private readonly Dictionary<WeaponModType, List<DiscoveredMod>> _modsByType = new Dictionary<WeaponModType, List<DiscoveredMod>>();
    private readonly Dictionary<string, DiscoveredMod> _modsById = new Dictionary<string, DiscoveredMod>(StringComparer.OrdinalIgnoreCase);

    // Filter & navigation state
    private readonly List<int> _visibleIndices = new List<int>();
    private int _sourceFilterIndex = 0;
    private string _searchQuery = "";
    private int _selectedVisiblePos = 0;
    private int _copyFromIndex = 0;
    private bool _showBundlesFoldout = true;
    private bool _previewFemale = false;
    private bool _showNumericFields = true;
    private bool _hasUnexportedChanges = false;
    private string _statusMessage = "";
    private Vector2 _scrollPos;

    // Per-slot UI foldout states
    private readonly Dictionary<WeaponModType, bool> _slotVisible = new Dictionary<WeaponModType, bool>();
    private readonly Dictionary<WeaponModType, string> _slotPreviewModId = new Dictionary<WeaponModType, string>();
    private readonly Dictionary<WeaponModType, bool> _slotShowModsFoldout = new Dictionary<WeaponModType, bool>();
    private readonly Dictionary<WeaponModType, bool> _slotShowOtherGroupMods = new Dictionary<WeaponModType, bool>();
    private readonly Dictionary<WeaponModType, bool> _slotShowHiddenFoldout = new Dictionary<WeaponModType, bool>();
    private readonly Dictionary<string, bool> _modOffsetFoldout = new Dictionary<string, bool>(StringComparer.OrdinalIgnoreCase);

    // Live Scene preview objects
    private GameObject _previewContainer;
    private GameObject _weaponInstance;
    private readonly Dictionary<WeaponModType, GameObject> _slotObjects = new Dictionary<WeaponModType, GameObject>();
    private readonly Dictionary<WeaponModType, GameObject> _slotOffsetObjects = new Dictionary<WeaponModType, GameObject>();
    private readonly List<string> _currentWeaponMeshPaths = new List<string>();
    private bool _redirectingSelection = false;
    private bool _suppressLiveSync = false;

    [SerializeField] private string _savedSelectedWeaponId;

    [MenuItem("Game/Universal Weapon Mod Aligner")]
    public static void Open()
    {
        UniversalWeaponModAlignerWindow window = GetWindow<UniversalWeaponModAlignerWindow>("Universal Weapon Aligner");
        window.minSize = new Vector2(520f, 650f);
        window.Show();
    }

    private bool BundlesLoaded { get { return _loadedBundles.Count > 0 && _allWeapons.Count > 0; } }

    private WorkingWeapon CurrentWeapon
    {
        get
        {
            if (_visibleIndices.Count == 0 || _selectedVisiblePos < 0 || _selectedVisiblePos >= _visibleIndices.Count)
            {
                return null;
            }
            return _allWeapons[_visibleIndices[_selectedVisiblePos]];
        }
    }

    private void OnEnable()
    {
        LoadPreferences();
        for (int i = 0; i < EditableSlots.Length; i++)
        {
            WeaponModType s = EditableSlots[i];
            if (!_slotVisible.ContainsKey(s)) _slotVisible[s] = true;
            if (!_slotShowModsFoldout.ContainsKey(s)) _slotShowModsFoldout[s] = false;
            if (!_slotShowOtherGroupMods.ContainsKey(s)) _slotShowOtherGroupMods[s] = false;
            if (!_slotShowHiddenFoldout.ContainsKey(s)) _slotShowHiddenFoldout[s] = false;
        }

        Selection.selectionChanged -= OnEditorSelectionChanged;
        Selection.selectionChanged += OnEditorSelectionChanged;
        SceneView.duringSceneGui -= OnSceneGUI;
        SceneView.duringSceneGui += OnSceneGUI;
    }

    private void OnDisable()
    {
        Selection.selectionChanged -= OnEditorSelectionChanged;
        SceneView.duringSceneGui -= OnSceneGUI;
        CaptureSceneIntoWorkingWeapon(false);
        if (_hasUnexportedChanges) SaveDraftJson();
        CleanupPreview();
        UnloadAllBundles();
    }

    private void OnDestroy()
    {
        Selection.selectionChanged -= OnEditorSelectionChanged;
        SceneView.duringSceneGui -= OnSceneGUI;
        CaptureSceneIntoWorkingWeapon(false);
        if (_hasUnexportedChanges) SaveDraftJson();
        CleanupPreview();
        UnloadAllBundles();
    }

    private void LoadPreferences()
    {
        _gameDataDir = EditorPrefs.GetString(PrefKeyGameDataDir, "");
        if (string.IsNullOrEmpty(_gameDataDir) || !Directory.Exists(_gameDataDir))
        {
            _gameDataDir = DetectDefaultGameDataDir();
        }

        string rawMods = EditorPrefs.GetString(PrefKeyModBundles, "");
        _modBundlePaths.Clear();
        if (!string.IsNullOrEmpty(rawMods))
        {
            string[] split = rawMods.Split(new[] { '|' }, StringSplitOptions.RemoveEmptyEntries);
            for (int i = 0; i < split.Length; i++)
            {
                string trimmed = split[i].Trim();
                if (!string.IsNullOrEmpty(trimmed) && !_modBundlePaths.Contains(trimmed))
                {
                    _modBundlePaths.Add(trimmed);
                }
            }
        }

        _exportJsonPath = EditorPrefs.GetString(PrefKeyExportJsonPath, "");
        string defaultLocalModsExport = DetectDefaultExportJsonPath();
        // Auto-migrate legacy AtomRPG_x64_Data\Mods path if user hasn't created a file there.
        if (string.IsNullOrEmpty(_exportJsonPath) ||
            (_exportJsonPath.IndexOf("AtomRPG_x64_Data", StringComparison.OrdinalIgnoreCase) >= 0 && !File.Exists(_exportJsonPath)))
        {
            _exportJsonPath = defaultLocalModsExport;
        }
    }

    private static string DetectDefaultExportJsonPath()
    {
        string userProfile = Environment.GetFolderPath(Environment.SpecialFolder.UserProfile);
        if (!string.IsNullOrEmpty(userProfile))
        {
            return Path.Combine(
                userProfile,
                "AppData", "LocalLow", "AtomTeam", "Atom", "Mods",
                "UniversalWeaponModFramework",
                UniversalWeaponModRegistry.DefaultConfigFileName);
        }
        return Path.Combine(Directory.GetCurrentDirectory(), UniversalWeaponModRegistry.DefaultConfigFileName);
    }

    private void SavePreferences()
    {
        EditorPrefs.SetString(PrefKeyGameDataDir, _gameDataDir ?? "");
        EditorPrefs.SetString(PrefKeyModBundles, string.Join("|", _modBundlePaths.ToArray()));
        EditorPrefs.SetString(PrefKeyExportJsonPath, _exportJsonPath ?? "");
    }

    private static string DetectDefaultGameDataDir()
    {
        string[] candidates =
        {
            @"D:\SteamLibrary\steamapps\common\ATOM RPG\AtomRPG_x64_Data",
            @"C:\Program Files (x86)\Steam\steamapps\common\ATOM RPG\AtomRPG_x64_Data",
            @"E:\SteamLibrary\steamapps\common\ATOM RPG\AtomRPG_x64_Data"
        };
        for (int i = 0; i < candidates.Length; i++)
        {
            if (Directory.Exists(candidates[i]))
            {
                return candidates[i];
            }
        }
        return "";
    }

    private void AutoDetectWorkshopModBundles()
    {
        List<string> workshopRoots = new List<string>();
        if (!string.IsNullOrEmpty(_gameDataDir))
        {
            try
            {
                DirectoryInfo dataDi = new DirectoryInfo(_gameDataDir);
                DirectoryInfo gameDi = dataDi.Parent;
                DirectoryInfo commonDi = gameDi != null ? gameDi.Parent : null;
                DirectoryInfo steamAppsDi = commonDi != null ? commonDi.Parent : null;
                if (steamAppsDi != null)
                {
                    string ws = Path.Combine(steamAppsDi.FullName, "workshop", "content", "552620");
                    if (Directory.Exists(ws)) workshopRoots.Add(ws);
                }
            }
            catch (Exception)
            {
            }
        }

        string[] extraCandidates =
        {
            @"D:\SteamLibrary\steamapps\workshop\content\552620",
            @"C:\Program Files (x86)\Steam\steamapps\workshop\content\552620",
            @"E:\SteamLibrary\steamapps\workshop\content\552620"
        };
        for (int i = 0; i < extraCandidates.Length; i++)
        {
            if (Directory.Exists(extraCandidates[i]) && !workshopRoots.Contains(extraCandidates[i]))
            {
                workshopRoots.Add(extraCandidates[i]);
            }
        }

        int added = 0;
        for (int r = 0; r < workshopRoots.Count; r++)
        {
            try
            {
                string[] modDirs = Directory.GetDirectories(workshopRoots[r]);
                for (int d = 0; d < modDirs.Length; d++)
                {
                    string[] files = Directory.GetFiles(modDirs[d], "*_resources", SearchOption.TopDirectoryOnly);
                    for (int f = 0; f < files.Length; f++)
                    {
                        if (files[f].EndsWith(".manifest", StringComparison.OrdinalIgnoreCase)) continue;
                        if (!_modBundlePaths.Any(p => string.Equals(p, files[f], StringComparison.OrdinalIgnoreCase)))
                        {
                            _modBundlePaths.Add(files[f]);
                            added++;
                        }
                    }

                    string[] bundles = Directory.GetFiles(modDirs[d], "*.bundle", SearchOption.TopDirectoryOnly);
                    for (int f = 0; f < bundles.Length; f++)
                    {
                        if (!_modBundlePaths.Any(p => string.Equals(p, bundles[f], StringComparison.OrdinalIgnoreCase)))
                        {
                            _modBundlePaths.Add(bundles[f]);
                            added++;
                        }
                    }
                }
            }
            catch (Exception ex)
            {
                Debug.LogWarning("[UniversalWeaponAligner] Workshop scan error: " + ex.Message);
            }
        }

        SavePreferences();
        _statusMessage = added > 0
            ? "Auto-detectados " + added + " bundle(s) da Steam Workshop! Clique em 'Carregar Bundles'."
            : "Nenhum novo bundle da Steam Workshop encontrado.";
    }

    // -------------------------------------------------------------------------
    // Bundle Loading & Universal Catalog Discovery
    // -------------------------------------------------------------------------

    private void LoadAllBundlesAndDiscover()
    {
        CaptureSceneIntoWorkingWeapon(false);
        if (_hasUnexportedChanges) SaveDraftJson();

        CleanupPreview();
        UnloadAllBundles();
        _allWeapons.Clear();
        _weaponsById.Clear();
        _allMods.Clear();
        _modsByType.Clear();
        _modsById.Clear();
        for (int i = 0; i < EditableSlots.Length; i++)
        {
            _modsByType[EditableSlots[i]] = new List<DiscoveredMod>();
        }

        SavePreferences();

        // Snapshot already-loaded AssetBundles (so we reuse Modkit's game_entities/game_res without duplicate LoadFromFile errors).
        Dictionary<string, AssetBundle> existingByName = new Dictionary<string, AssetBundle>(StringComparer.OrdinalIgnoreCase);
        List<AssetBundle> allExisting = new List<AssetBundle>();
        foreach (AssetBundle ab in AssetBundle.GetAllLoadedAssetBundles())
        {
            if (ab == null) continue;
            allExisting.Add(ab);
            if (!string.IsNullOrEmpty(ab.name))
            {
                existingByName[ab.name] = ab;
            }
        }

        // Priority order: 1) User Mod Bundles, 2) DLC Bundles, 3) Vanilla Bundles.
        // 1. User mod bundles
        for (int i = 0; i < _modBundlePaths.Count; i++)
        {
            string p = _modBundlePaths[i];
            if (string.IsNullOrEmpty(p) || !File.Exists(p)) continue;
            string tag = Path.GetFileName(p);
            TryAddBundle(tag, p, false, false, existingByName, allExisting);
        }

        // 2. DLC bundles (e.g. dlc_island.bundle)
        List<string> searchDirs = new List<string>();
        if (!string.IsNullOrEmpty(_gameDataDir))
        {
            string contentDir = Path.Combine(_gameDataDir, "StreamingAssets", "Content");
            string streamingDir = Path.Combine(_gameDataDir, "StreamingAssets");
            if (Directory.Exists(contentDir)) searchDirs.Add(contentDir);
            if (Directory.Exists(streamingDir)) searchDirs.Add(streamingDir);
            if (Directory.Exists(_gameDataDir)) searchDirs.Add(_gameDataDir);
        }

        for (int d = 0; d < searchDirs.Count; d++)
        {
            try
            {
                string[] dlcFiles = Directory.GetFiles(searchDirs[d], "dlc_*.bundle", SearchOption.TopDirectoryOnly);
                for (int f = 0; f < dlcFiles.Length; f++)
                {
                    string name = Path.GetFileName(dlcFiles[f]);
                    if (!_loadedBundles.Any(b => string.Equals(b.SourceTag, name, StringComparison.OrdinalIgnoreCase)))
                    {
                        TryAddBundle(name, dlcFiles[f], false, true, existingByName, allExisting);
                    }
                }
            }
            catch (Exception)
            {
            }
        }

        // 3. Vanilla bundles (game_entities, game_res)
        string[] vanillaNames = { "game_entities", "game_res" };
        for (int v = 0; v < vanillaNames.Length; v++)
        {
            string vn = vanillaNames[v];
            if (existingByName.ContainsKey(vn))
            {
                TryAddBundle(vn, "", true, false, existingByName, allExisting);
                continue;
            }

            bool foundOnDisk = false;
            for (int d = 0; d < searchDirs.Count; d++)
            {
                string candidate = Path.Combine(searchDirs[d], vn);
                if (File.Exists(candidate))
                {
                    TryAddBundle(vn, candidate, true, false, existingByName, allExisting);
                    foundOnDisk = true;
                    break;
                }
            }

            if (!foundOnDisk)
            {
                // Content fallback if Modkit loaded vanilla bundle with an empty AssetBundle.name.
                for (int e = 0; e < allExisting.Count; e++)
                {
                    AssetBundle ab = allExisting[e];
                    if (_loadedBundles.Any(b => b.Bundle == ab)) continue;
                    if (ab.Contains("assets/resources/entities/weapon/ak47.asset") ||
                        ab.Contains("assets/resources/models/attachments/collimator_1.fbx"))
                    {
                        _loadedBundles.Add(new LoadedBundleEntry
                        {
                            SourceTag = vn,
                            FilePath = "",
                            Bundle = ab,
                            Owned = false,
                            IsVanilla = true,
                            IsDlc = false
                        });
                        break;
                    }
                }
            }
        }

        if (_loadedBundles.Count == 0)
        {
            _statusMessage = "ERRO: nenhum bundle encontrado. Informe a pasta AtomRPG_x64_Data (ex.: D:\\SteamLibrary\\steamapps\\common\\ATOM RPG\\AtomRPG_x64_Data).";
            return;
        }

        DiscoverAllWeaponMods();
        DiscoverAllWeapons();

        // Overlay saved exported JSON first, then newer draft JSON on top.
        if (!string.IsNullOrEmpty(_exportJsonPath) && File.Exists(_exportJsonPath))
        {
            OverlayConfigJson(_exportJsonPath, false);
        }
        TryLoadDraftOverlay();

        RebuildVisibleList();
        RestoreSavedWeaponSelection();

        int vanillaCount = _allWeapons.Count(w => w.Discovery.IsVanilla);
        int dlcCount = _allWeapons.Count(w => w.Discovery.IsDlc);
        int modCount = _allWeapons.Count(w => !w.Discovery.IsVanilla && !w.Discovery.IsDlc);
        _statusMessage = string.Format(
            CultureInfo.InvariantCulture,
            "Carregado! {0} armas ({1} Vanilla, {2} DLC, {3} Mods) e {4} acessórios descobertos em {5} bundle(s).",
            _allWeapons.Count, vanillaCount, dlcCount, modCount, _allMods.Count, _loadedBundles.Count);

        _showBundlesFoldout = false;
        SpawnCurrentWeaponPreview();
    }

    private void TryAddBundle(
        string sourceTag,
        string filePath,
        bool isVanilla,
        bool isDlc,
        Dictionary<string, AssetBundle> existingByName,
        List<AssetBundle> allExisting)
    {
        AssetBundle ab = null;
        bool owned = false;

        if (!string.IsNullOrEmpty(sourceTag) && existingByName.TryGetValue(sourceTag, out ab) && ab != null)
        {
            owned = false;
        }
        else if (!string.IsNullOrEmpty(filePath) && File.Exists(filePath))
        {
            try
            {
                ab = AssetBundle.LoadFromFile(filePath);
                owned = ab != null;
            }
            catch (Exception ex)
            {
                Debug.LogWarning("[UniversalWeaponAligner] Could not load bundle '" + filePath + "': " + ex.Message);
            }
        }

        if (ab == null) return;
        if (_loadedBundles.Any(b => b.Bundle == ab)) return;

        _loadedBundles.Add(new LoadedBundleEntry
        {
            SourceTag = sourceTag,
            FilePath = filePath,
            Bundle = ab,
            Owned = owned,
            IsVanilla = isVanilla,
            IsDlc = isDlc
        });
    }

    private void UnloadAllBundles()
    {
        for (int i = 0; i < _loadedBundles.Count; i++)
        {
            LoadedBundleEntry entry = _loadedBundles[i];
            if (entry != null && entry.Owned && entry.Bundle != null)
            {
                entry.Bundle.Unload(true);
            }
        }
        _loadedBundles.Clear();
    }

    private void DiscoverAllWeaponMods()
    {
        for (int b = 0; b < _loadedBundles.Count; b++)
        {
            LoadedBundleEntry entry = _loadedBundles[b];
            string[] names = entry.Bundle.GetAllAssetNames();
            for (int i = 0; i < names.Length; i++)
            {
                string modId;
                if (!TryExtractFlatId(names[i], WeaponModAssetPrefix, ".asset", out modId))
                {
                    continue;
                }
                if (_modsById.ContainsKey(modId))
                {
                    continue;
                }

                WeaponModProto proto = entry.Bundle.LoadAsset<WeaponModProto>(names[i]);
                if (proto == null) continue;

                DiscoveredMod dm = new DiscoveredMod
                {
                    ModId = proto.name,
                    ModType = proto.ModType,
                    WeaponFits = proto.WeaponFits,
                    InstalledVisualIsPrefab = proto.InstalledVisualIsPrefab,
                    SourceTag = entry.IsVanilla ? "Vanilla" : (entry.IsDlc ? "DLC" : entry.SourceTag)
                };

                if (proto.FitList != null)
                {
                    for (int f = 0; f < proto.FitList.Count; f++)
                    {
                        if (proto.FitList[f] != null && !string.IsNullOrEmpty(proto.FitList[f].name))
                        {
                            dm.FitListWeaponIds.Add(proto.FitList[f].name);
                        }
                    }
                }

                _modsById[dm.ModId] = dm;
                _allMods.Add(dm);
                if (_modsByType.ContainsKey(dm.ModType))
                {
                    _modsByType[dm.ModType].Add(dm);
                }
            }
        }

        foreach (KeyValuePair<WeaponModType, List<DiscoveredMod>> kv in _modsByType)
        {
            kv.Value.Sort((a, b) => string.Compare(a.ModId, b.ModId, StringComparison.OrdinalIgnoreCase));
        }
    }

    private void DiscoverAllWeapons()
    {
        Dictionary<string, DiscoveredWeapon> map = new Dictionary<string, DiscoveredWeapon>(StringComparer.OrdinalIgnoreCase);

        for (int b = 0; b < _loadedBundles.Count; b++)
        {
            LoadedBundleEntry entry = _loadedBundles[b];
            string[] names = entry.Bundle.GetAllAssetNames();

            for (int i = 0; i < names.Length; i++)
            {
                string n = names[i];
                string id;
                if (TryExtractFlatId(n, WeaponAssetPrefix, ".asset", out id))
                {
                    DiscoveredWeapon dw;
                    if (!map.TryGetValue(id, out dw))
                    {
                        dw = new DiscoveredWeapon
                        {
                            WeaponId = id,
                            SourceTag = entry.IsVanilla ? "Vanilla" : (entry.IsDlc ? "DLC" : entry.SourceTag),
                            IsVanilla = entry.IsVanilla,
                            IsDlc = entry.IsDlc
                        };
                        map[id] = dw;
                    }
                    if (dw.ProtoBundle == null)
                    {
                        dw.ProtoBundle = entry;
                        dw.ProtoAssetPath = n;
                    }
                }
                else if (TryExtractFlatId(n, WeaponAssetPrefix, ".prefab", out id))
                {
                    DiscoveredWeapon dw;
                    if (!map.TryGetValue(id, out dw))
                    {
                        dw = new DiscoveredWeapon
                        {
                            WeaponId = id,
                            SourceTag = entry.IsVanilla ? "Vanilla" : (entry.IsDlc ? "DLC" : entry.SourceTag),
                            IsVanilla = entry.IsVanilla,
                            IsDlc = entry.IsDlc
                        };
                        map[id] = dw;
                    }
                    if (dw.PrefabBundle == null)
                    {
                        dw.PrefabBundle = entry;
                        dw.PrefabAssetPath = n;
                    }
                }
            }
        }

        // Only keep real weapons that have a visual prefab (skip unarmed/monster invisible attacks).
        List<DiscoveredWeapon> valid = map.Values
            .Where(dw => dw.PrefabBundle != null && !string.IsNullOrEmpty(dw.PrefabAssetPath))
            .OrderBy(dw => dw.IsVanilla ? 0 : (dw.IsDlc ? 1 : 2))
            .ThenBy(dw => dw.WeaponId, StringComparer.OrdinalIgnoreCase)
            .ToList();

        for (int i = 0; i < valid.Count; i++)
        {
            DiscoveredWeapon dw = valid[i];
            // Read lightweight WeaponProto metadata up-front so filter ("Sem Slots") and dropdown tags are accurate.
            if (dw.ProtoBundle != null && !string.IsNullOrEmpty(dw.ProtoAssetPath))
            {
                WeaponProto proto = dw.ProtoBundle.Bundle.LoadAsset<WeaponProto>(dw.ProtoAssetPath);
                if (proto != null)
                {
                    if (!proto.HasModel) continue;
                    dw.OriginalAttachments = proto.Attachments;
                    dw.OriginalWeaponModFits = proto.WeaponModFits;
                }
            }

            WorkingWeapon ww = new WorkingWeapon
            {
                Discovery = dw,
                Modified = false,
                Calibrated = false,
                Attachments = dw.OriginalAttachments,
                WeaponModFits = dw.OriginalWeaponModFits
            };

            _allWeapons.Add(ww);
            _weaponsById[dw.WeaponId] = ww;
        }
    }

    private void EnsurePrefabBaselineLoaded(WorkingWeapon ww)
    {
        if (ww == null || ww.Discovery == null || ww.Discovery.BaselineLoaded)
        {
            return;
        }

        ww.Discovery.BaselineLoaded = true;
        GameObject prefab = ww.Discovery.PrefabBundle.Bundle.LoadAsset<GameObject>(ww.Discovery.PrefabAssetPath);
        if (prefab == null) return;

        WeaponLink wl = prefab.GetComponent<WeaponLink>();
        if (wl == null) wl = prefab.GetComponentInChildren<WeaponLink>(true);
        if (wl == null || wl.attachments == null) return;

        Transform root = prefab.transform;
        for (int i = 0; i < wl.attachments.Length; i++)
        {
            WeaponLink.Attachment a = wl.attachments[i];
            GameObject maleGo = a.maleLink != null ? a.maleLink : a.link;
            if (maleGo == null) continue;

            Vector3 pos;
            Vector3 euler;
            Vector3 scale;
            ComputeTransformRelativeToRoot(root, maleGo.transform, out pos, out euler, out scale);

            UniversalSocketSpec ss = UniversalSocketSpec.Create(a.weaponModType, RoundVec(pos), RoundVec(euler), RoundVec(scale));

            if (a.femaleLink != null && a.femaleLink != maleGo)
            {
                Vector3 fPos;
                Vector3 fEuler;
                Vector3 fScale;
                ComputeTransformRelativeToRoot(root, a.femaleLink.transform, out fPos, out fEuler, out fScale);
                ss.HasFemaleOverride = true;
                ss.FemaleLocalPosition = RoundVec(fPos);
                ss.FemaleLocalEulerAngles = RoundVec(fEuler);
                ss.FemaleLocalScale = RoundVec(fScale);
            }

            if (a.hidden != null && a.hidden.Length > 0)
            {
                for (int h = 0; h < a.hidden.Length; h++)
                {
                    if (a.hidden[h] != null)
                    {
                        string rel = UniversalWeaponModPatcher.GetRelativeTransformPath(root, a.hidden[h].transform);
                        if (!string.IsNullOrEmpty(rel))
                        {
                            ss.HiddenMeshNames.Add(rel);
                        }
                    }
                }
            }

            ww.Discovery.OriginalSockets[a.weaponModType] = ss;
            if (!ww.Sockets.ContainsKey(a.weaponModType))
            {
                ww.Sockets[a.weaponModType] = ss;
            }
        }
    }

    private static void ComputeTransformRelativeToRoot(
        Transform root,
        Transform target,
        out Vector3 localPos,
        out Vector3 localEuler,
        out Vector3 localScale)
    {
        if (target.parent == root)
        {
            localPos = target.localPosition;
            localEuler = target.localEulerAngles;
            localScale = target.localScale;
            return;
        }

        Matrix4x4 m = root.worldToLocalMatrix * target.localToWorldMatrix;
        localPos = m.MultiplyPoint3x4(Vector3.zero);
        Quaternion rot = Quaternion.Inverse(root.rotation) * target.rotation;
        localEuler = rot.eulerAngles;
        localScale = new Vector3(
            m.GetColumn(0).magnitude,
            m.GetColumn(1).magnitude,
            m.GetColumn(2).magnitude);
    }

    private static bool TryExtractFlatId(string assetPath, string prefix, string ext, out string id)
    {
        id = null;
        if (string.IsNullOrEmpty(assetPath)) return false;
        if (!assetPath.StartsWith(prefix, StringComparison.OrdinalIgnoreCase) ||
            !assetPath.EndsWith(ext, StringComparison.OrdinalIgnoreCase))
        {
            return false;
        }
        string rest = assetPath.Substring(prefix.Length, assetPath.Length - prefix.Length - ext.Length);
        if (rest.Length == 0 || rest.IndexOf('/') >= 0) return false;
        id = rest.ToLowerInvariant();
        return true;
    }

    // -------------------------------------------------------------------------
    // Filtering & Selection
    // -------------------------------------------------------------------------

    private void RebuildVisibleList()
    {
        string prevId = CurrentWeapon != null ? CurrentWeapon.Discovery.WeaponId : null;
        _visibleIndices.Clear();

        string q = string.IsNullOrEmpty(_searchQuery) ? "" : _searchQuery.Trim().ToLowerInvariant();

        for (int i = 0; i < _allWeapons.Count; i++)
        {
            WorkingWeapon w = _allWeapons[i];
            switch (_sourceFilterIndex)
            {
                case 1: // Vanilla
                    if (!w.Discovery.IsVanilla) continue;
                    break;
                case 2: // DLC
                    if (!w.Discovery.IsDlc) continue;
                    break;
                case 3: // Mods
                    if (w.Discovery.IsVanilla || w.Discovery.IsDlc) continue;
                    break;
                case 4: // Editadas
                    if (!w.Modified) continue;
                    break;
                case 5: // Sem Slots
                    if (w.Attachments != 0) continue;
                    break;
            }

            if (q.Length > 0)
            {
                bool matchId = w.Discovery.WeaponId.ToLowerInvariant().Contains(q);
                bool matchSrc = w.Discovery.SourceTag.ToLowerInvariant().Contains(q);
                bool matchFit = w.WeaponModFits.ToString().ToLowerInvariant().Contains(q);
                if (!matchId && !matchSrc && !matchFit) continue;
            }

            _visibleIndices.Add(i);
        }

        _selectedVisiblePos = 0;
        if (!string.IsNullOrEmpty(prevId))
        {
            for (int i = 0; i < _visibleIndices.Count; i++)
            {
                if (string.Equals(_allWeapons[_visibleIndices[i]].Discovery.WeaponId, prevId, StringComparison.OrdinalIgnoreCase))
                {
                    _selectedVisiblePos = i;
                    break;
                }
            }
        }
    }

    private void RestoreSavedWeaponSelection()
    {
        if (string.IsNullOrEmpty(_savedSelectedWeaponId)) return;
        for (int i = 0; i < _visibleIndices.Count; i++)
        {
            if (string.Equals(_allWeapons[_visibleIndices[i]].Discovery.WeaponId, _savedSelectedWeaponId, StringComparison.OrdinalIgnoreCase))
            {
                _selectedVisiblePos = i;
                return;
            }
        }
    }

    // -------------------------------------------------------------------------
    // Scene View Preview, Handles & Live Sync
    // -------------------------------------------------------------------------

    private void OnEditorSelectionChanged()
    {
        if (_redirectingSelection || _previewContainer == null || _slotObjects.Count == 0)
        {
            return;
        }

        GameObject active = Selection.activeGameObject;
        if (active == null) return;

        Transform sel = active.transform;
        if (!sel.IsChildOf(_previewContainer.transform))
        {
            return;
        }

        // Allow selecting SOCKET_* or OFFSET_* directly; redirect any Preview_* click to its parent SOCKET_*.
        foreach (KeyValuePair<WeaponModType, GameObject> kv in _slotOffsetObjects)
        {
            if (kv.Value != null && sel == kv.Value.transform)
            {
                Repaint();
                return;
            }
        }

        foreach (KeyValuePair<WeaponModType, GameObject> kv in _slotObjects)
        {
            GameObject slotGo = kv.Value;
            if (slotGo == null) continue;
            if (sel == slotGo.transform)
            {
                Repaint();
                return;
            }
            if (sel.IsChildOf(slotGo.transform))
            {
                _redirectingSelection = true;
                try
                {
                    Selection.objects = new UnityEngine.Object[] { slotGo };
                    Selection.activeGameObject = slotGo;
                }
                finally
                {
                    _redirectingSelection = false;
                }
                Repaint();
                return;
            }
        }

        // Block selecting the gun itself so the weapon mesh can NEVER be moved accidentally.
        _redirectingSelection = true;
        try
        {
            Selection.objects = new UnityEngine.Object[0];
            Selection.activeObject = null;
        }
        finally
        {
            _redirectingSelection = false;
        }
    }

    private void OnSceneGUI(SceneView sceneView)
    {
        if (!BundlesLoaded || _weaponInstance == null || _slotObjects.Count == 0)
        {
            return;
        }

        if (!_suppressLiveSync)
        {
            CaptureSceneIntoWorkingWeapon(false);
        }

        GUIStyle labelStyle = new GUIStyle(EditorStyles.boldLabel);
        labelStyle.fontSize = 11;

        foreach (KeyValuePair<WeaponModType, GameObject> kv in _slotObjects)
        {
            GameObject slotGo = kv.Value;
            if (slotGo == null || !slotGo.activeInHierarchy) continue;

            GameObject offsetGo;
            _slotOffsetObjects.TryGetValue(kv.Key, out offsetGo);

            bool isSelected = Selection.activeGameObject == slotGo ||
                              (offsetGo != null && Selection.activeGameObject == offsetGo);
            Vector3 worldPos = slotGo.transform.position;
            float handleSize = HandleUtility.GetHandleSize(worldPos) * 0.055f;

            Handles.color = isSelected ? Color.yellow : new Color(0.2f, 0.9f, 1f, 0.9f);
            if (Handles.Button(worldPos, Quaternion.identity, handleSize, handleSize * 1.4f, Handles.SphereHandleCap))
            {
                Selection.objects = new UnityEngine.Object[] { slotGo };
                Selection.activeGameObject = slotGo;
                if (Tools.current == Tool.None || Tools.current == Tool.View)
                {
                    Tools.current = Tool.Move;
                }
                Repaint();
            }

            labelStyle.normal.textColor = isSelected ? Color.yellow : new Color(0.75f, 0.98f, 1f, 1f);
            Handles.Label(worldPos + Vector3.up * (handleSize * 1.6f), kv.Key.ToString(), labelStyle);
        }
    }

    private void OnInspectorUpdate()
    {
        if (BundlesLoaded && _weaponInstance != null)
        {
            if (!_suppressLiveSync)
            {
                CaptureSceneIntoWorkingWeapon(false);
            }
            Repaint();
        }
    }

    private void CleanupPreview()
    {
        if (_previewContainer != null)
        {
            bool clearSel = false;
            if (Selection.activeGameObject != null && Selection.activeGameObject.transform.IsChildOf(_previewContainer.transform))
            {
                clearSel = true;
            }
            else if (Selection.objects != null)
            {
                for (int i = 0; i < Selection.objects.Length; i++)
                {
                    GameObject go = Selection.objects[i] as GameObject;
                    if (go != null && go.transform.IsChildOf(_previewContainer.transform))
                    {
                        clearSel = true;
                        break;
                    }
                }
            }

            if (clearSel)
            {
                _redirectingSelection = true;
                try
                {
                    Selection.objects = new UnityEngine.Object[0];
                    Selection.activeObject = null;
                    ActiveEditorTracker.sharedTracker.ForceRebuild();
                }
                finally
                {
                    _redirectingSelection = false;
                }
            }
        }

        _slotObjects.Clear();
        _slotOffsetObjects.Clear();
        _currentWeaponMeshPaths.Clear();
        _weaponInstance = null;

        if (_previewContainer != null)
        {
            DestroyImmediate(_previewContainer);
            _previewContainer = null;
        }
    }

    private static void SetHideFlagsRecursive(GameObject root, HideFlags flags)
    {
        if (root == null) return;
        root.hideFlags = flags;
        foreach (Transform child in root.transform)
        {
            SetHideFlagsRecursive(child.gameObject, flags);
        }
    }

    private void SpawnCurrentWeaponPreview()
    {
        _suppressLiveSync = true;
        try
        {
            CleanupPreview();

            WorkingWeapon ww = CurrentWeapon;
            if (ww == null || !BundlesLoaded)
            {
                return;
            }

            EnsurePrefabBaselineLoaded(ww);

            GameObject prefab = ww.Discovery.PrefabBundle.Bundle.LoadAsset<GameObject>(ww.Discovery.PrefabAssetPath);
            if (prefab == null)
            {
                _statusMessage = "Falha ao carregar prefab: " + ww.Discovery.PrefabAssetPath;
                return;
            }

            _previewContainer = new GameObject("_UniversalAlignerPreview_" + ww.Discovery.WeaponId);
            _previewContainer.hideFlags = HideFlags.DontSave | HideFlags.NotEditable;

            if (FindObjectsByType<Light>(FindObjectsSortMode.None).Length == 0)
            {
                GameObject lightGo = new GameObject("_PreviewLight");
                lightGo.transform.SetParent(_previewContainer.transform, false);
                lightGo.transform.rotation = Quaternion.Euler(45f, -35f, 0f);
                Light l = lightGo.AddComponent<Light>();
                l.type = LightType.Directional;
                l.intensity = 1.2f;
                lightGo.hideFlags = HideFlags.DontSave | HideFlags.NotEditable;
            }

            _weaponInstance = Instantiate(prefab, _previewContainer.transform, false);
            _weaponInstance.name = ww.Discovery.WeaponId;
            _weaponInstance.transform.localPosition = Vector3.zero;
            _weaponInstance.transform.localRotation = Quaternion.identity;
            _weaponInstance.transform.localScale = Vector3.one;

            CollectWeaponMeshPaths(_weaponInstance.transform);

            SetHideFlagsRecursive(_weaponInstance, HideFlags.DontSave | HideFlags.NotEditable);
            SceneVisibilityManager.instance.DisablePicking(_previewContainer, true);

            ApplyGenderPreviewVisibility();
            RebuildSlotPreviewObjects(ww);
            FocusSceneViewOnPreview();
        }
        finally
        {
            _suppressLiveSync = false;
        }
    }

    private void CollectWeaponMeshPaths(Transform root)
    {
        _currentWeaponMeshPaths.Clear();
        if (root == null) return;

        Renderer[] renderers = root.GetComponentsInChildren<Renderer>(true);
        HashSet<string> seen = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        for (int i = 0; i < renderers.Length; i++)
        {
            if (renderers[i] == null) continue;
            string rel = UniversalWeaponModPatcher.GetRelativeTransformPath(root, renderers[i].transform);
            if (!string.IsNullOrEmpty(rel) && seen.Add(rel))
            {
                _currentWeaponMeshPaths.Add(rel);
            }
        }
        _currentWeaponMeshPaths.Sort(StringComparer.OrdinalIgnoreCase);
    }

    private void ApplyGenderPreviewVisibility()
    {
        if (_weaponInstance == null) return;
        GenderLink[] links = _weaponInstance.GetComponentsInChildren<GenderLink>(true);
        if (links == null || links.Length == 0) return;

        CreatureProto.GenderType target = _previewFemale ? CreatureProto.GenderType.Female : CreatureProto.GenderType.Male;
        for (int i = 0; i < links.Length; i++)
        {
            if (links[i] != null)
            {
                links[i].gameObject.SetActive(links[i].gender == target);
            }
        }
    }

    private void ApplyHiddenMeshPreview(WorkingWeapon ww)
    {
        if (_weaponInstance == null || ww == null) return;

        // First restore all weapon mesh renderers to active (respecting GenderLink parent state).
        for (int i = 0; i < _currentWeaponMeshPaths.Count; i++)
        {
            Transform t = _weaponInstance.transform.Find(_currentWeaponMeshPaths[i]);
            if (t != null)
            {
                GenderLink gl = t.GetComponent<GenderLink>();
                if (gl == null)
                {
                    t.gameObject.SetActive(true);
                }
            }
        }

        // Then hide any mesh listed in an enabled + visible slot's HiddenMeshNames.
        for (int s = 0; s < EditableSlots.Length; s++)
        {
            WeaponModType modType = EditableSlots[s];
            if (!IsSlotEnabled(ww.Attachments, modType)) continue;
            bool vis = !_slotVisible.ContainsKey(modType) || _slotVisible[modType];
            if (!vis) continue;

            UniversalSocketSpec ss;
            if (!ww.Sockets.TryGetValue(modType, out ss) || ss.HiddenMeshNames == null) continue;

            for (int h = 0; h < ss.HiddenMeshNames.Count; h++)
            {
                Transform t = _weaponInstance.transform.Find(ss.HiddenMeshNames[h]);
                if (t != null)
                {
                    t.gameObject.SetActive(false);
                }
            }
        }
    }

    private void RebuildSlotPreviewObjects(WorkingWeapon ww)
    {
        bool prevSuppress = _suppressLiveSync;
        _suppressLiveSync = true;
        try
        {
            WeaponModType? prevSelectedSlot = null;
            bool prevSelectedWasOffset = false;

            if (Selection.activeGameObject != null)
            {
                foreach (KeyValuePair<WeaponModType, GameObject> kv in _slotOffsetObjects)
                {
                    if (kv.Value != null && Selection.activeGameObject == kv.Value)
                    {
                        prevSelectedSlot = kv.Key;
                        prevSelectedWasOffset = true;
                        break;
                    }
                }
                if (!prevSelectedSlot.HasValue)
                {
                    foreach (KeyValuePair<WeaponModType, GameObject> kv in _slotObjects)
                    {
                        if (kv.Value != null && (Selection.activeGameObject == kv.Value || Selection.activeGameObject.transform.IsChildOf(kv.Value.transform)))
                        {
                            prevSelectedSlot = kv.Key;
                            break;
                        }
                    }
                }
            }

            if (prevSelectedSlot.HasValue)
            {
                _redirectingSelection = true;
                try
                {
                    Selection.objects = new UnityEngine.Object[0];
                    Selection.activeObject = null;
                }
                finally
                {
                    _redirectingSelection = false;
                }
            }

            foreach (KeyValuePair<WeaponModType, GameObject> kv in _slotObjects)
            {
                if (kv.Value != null) DestroyImmediate(kv.Value);
            }
            _slotObjects.Clear();
            _slotOffsetObjects.Clear();

            if (_weaponInstance == null || ww == null) return;

            WeaponLink wl = _weaponInstance.GetComponent<WeaponLink>() ?? _weaponInstance.GetComponentInChildren<WeaponLink>(true);
            Transform maleChild;
            Transform femaleChild;
            UniversalWeaponModPatcher.FindGenderChildren(_weaponInstance.transform, out maleChild, out femaleChild);
            bool hasDistinctFemale = UniversalWeaponModPatcher.HasDistinctGenderDelta(maleChild, femaleChild);

            for (int i = 0; i < EditableSlots.Length; i++)
            {
                WeaponModType modType = EditableSlots[i];
                if (!IsSlotEnabled(ww.Attachments, modType)) continue;

                UniversalSocketSpec socketSpec;
                if (!ww.Sockets.TryGetValue(modType, out socketSpec))
                {
                    if (!ww.Discovery.OriginalSockets.TryGetValue(modType, out socketSpec))
                    {
                        socketSpec = UniversalWeaponModPatcher.EstimateDefaultSocket(_weaponInstance, wl, ww.WeaponModFits, modType);
                    }
                    ww.Sockets[modType] = socketSpec;
                }

                Vector3 pos = socketSpec.LocalPosition;
                Vector3 euler = socketSpec.LocalEulerAngles;
                Vector3 scale = socketSpec.LocalScale.sqrMagnitude < 0.000001f ? Vector3.one : socketSpec.LocalScale;

                if (_previewFemale)
                {
                    if (socketSpec.HasFemaleOverride)
                    {
                        pos = socketSpec.FemaleLocalPosition;
                        euler = socketSpec.FemaleLocalEulerAngles;
                        scale = socketSpec.FemaleLocalScale.sqrMagnitude < 0.000001f ? Vector3.one : socketSpec.FemaleLocalScale;
                    }
                    else if (hasDistinctFemale)
                    {
                        UniversalWeaponModPatcher.ComputeFemaleSocketFromGenderDelta(
                            _weaponInstance.transform, maleChild, femaleChild,
                            pos, euler, scale,
                            out pos, out euler, out scale);
                    }
                }

                GameObject slotGo = new GameObject("SOCKET_" + modType);
                slotGo.hideFlags = HideFlags.DontSave;
                slotGo.transform.SetParent(_weaponInstance.transform, false);
                slotGo.transform.localPosition = pos;
                slotGo.transform.localEulerAngles = euler;
                slotGo.transform.localScale = scale;

                string previewModId = ResolvePreviewModId(ww, modType);
                if (!string.IsNullOrEmpty(previewModId))
                {
                    GameObject offsetGo = new GameObject("OFFSET_" + previewModId);
                    offsetGo.hideFlags = HideFlags.DontSave;
                    offsetGo.transform.SetParent(slotGo.transform, false);

                    UniversalPerModOffset off;
                    string oKey = WorkingWeapon.OffsetKey(modType, previewModId);
                    if (ww.PerModOffsets.TryGetValue(oKey, out off) && off != null)
                    {
                        bool useFem = _previewFemale && off.HasFemaleOverride;
                        offsetGo.transform.localPosition = useFem ? off.FemalePositionOffset : off.PositionOffset;
                        offsetGo.transform.localEulerAngles = useFem ? off.FemaleEulerOffset : off.EulerOffset;
                        Vector3 sc = useFem ? off.FemaleScaleMultiplier : off.ScaleMultiplier;
                        offsetGo.transform.localScale = sc.sqrMagnitude < 0.000001f ? Vector3.one : sc;
                    }
                    else
                    {
                        offsetGo.transform.localPosition = Vector3.zero;
                        offsetGo.transform.localEulerAngles = Vector3.zero;
                        offsetGo.transform.localScale = Vector3.one;
                    }

                    _slotOffsetObjects[modType] = offsetGo;

                    GameObject visPrefab = LoadAttachmentVisual(previewModId);
                    if (visPrefab != null)
                    {
                        GameObject visInst = Instantiate(visPrefab, offsetGo.transform, false);
                        visInst.name = "Preview_" + previewModId;
                        SetHideFlagsRecursive(visInst, HideFlags.DontSave | HideFlags.NotEditable);
                        SceneVisibilityManager.instance.EnablePicking(visInst, true);
                    }
                }

                SceneVisibilityManager.instance.EnablePicking(slotGo, false);

                bool vis = !_slotVisible.ContainsKey(modType) || _slotVisible[modType];
                slotGo.SetActive(vis);
                _slotObjects[modType] = slotGo;
            }

            ApplyHiddenMeshPreview(ww);

            if (prevSelectedSlot.HasValue)
            {
                GameObject restored = null;
                if (prevSelectedWasOffset)
                {
                    _slotOffsetObjects.TryGetValue(prevSelectedSlot.Value, out restored);
                }
                if (restored == null)
                {
                    _slotObjects.TryGetValue(prevSelectedSlot.Value, out restored);
                }
                if (restored != null)
                {
                    _redirectingSelection = true;
                    try
                    {
                        Selection.objects = new UnityEngine.Object[] { restored };
                        Selection.activeGameObject = restored;
                    }
                    finally
                    {
                        _redirectingSelection = false;
                    }
                }
            }
        }
        finally
        {
            _suppressLiveSync = prevSuppress;
        }
    }

    private string ResolvePreviewModId(WorkingWeapon ww, WeaponModType modType)
    {
        List<DiscoveredMod> allForSlot;
        if (!_modsByType.TryGetValue(modType, out allForSlot) || allForSlot.Count == 0)
        {
            return null;
        }

        string current;
        if (_slotPreviewModId.TryGetValue(modType, out current) && !string.IsNullOrEmpty(current))
        {
            if (allForSlot.Any(m => string.Equals(m.ModId, current, StringComparison.OrdinalIgnoreCase)))
            {
                return current;
            }
        }

        // Prefer the first currently-enabled attachment for this weapon & slot.
        for (int i = 0; i < allForSlot.Count; i++)
        {
            if (IsModAllowedInWorkingWeapon(ww, allForSlot[i]))
            {
                _slotPreviewModId[modType] = allForSlot[i].ModId;
                return allForSlot[i].ModId;
            }
        }

        _slotPreviewModId[modType] = allForSlot[0].ModId;
        return allForSlot[0].ModId;
    }

    private GameObject LoadAttachmentVisual(string modId)
    {
        if (string.IsNullOrEmpty(modId)) return null;
        string lowerId = modId.ToLowerInvariant();
        string basePath = AttachmentModelPrefix + lowerId;

        DiscoveredMod dm;
        bool preferPrefab = _modsById.TryGetValue(modId, out dm) && dm.InstalledVisualIsPrefab;
        string[] paths = preferPrefab
            ? new[] { basePath + ".prefab", basePath + ".fbx" }
            : new[] { basePath + ".fbx", basePath + ".prefab" };

        for (int b = 0; b < _loadedBundles.Count; b++)
        {
            AssetBundle ab = _loadedBundles[b].Bundle;
            if (ab == null) continue;
            for (int p = 0; p < paths.Length; p++)
            {
                if (ab.Contains(paths[p]))
                {
                    GameObject go = ab.LoadAsset<GameObject>(paths[p]);
                    if (go != null) return go;
                }
            }
        }
        return null;
    }

    private void CaptureSceneIntoWorkingWeapon(bool markCalibrated)
    {
        WorkingWeapon ww = CurrentWeapon;
        if (ww == null || _weaponInstance == null) return;

        Transform maleChild;
        Transform femaleChild;
        UniversalWeaponModPatcher.FindGenderChildren(_weaponInstance.transform, out maleChild, out femaleChild);
        bool hasDistinctFemale = UniversalWeaponModPatcher.HasDistinctGenderDelta(maleChild, femaleChild);
        bool anyChanged = false;

        foreach (KeyValuePair<WeaponModType, GameObject> kv in _slotObjects)
        {
            WeaponModType modType = kv.Key;
            GameObject slotGo = kv.Value;
            if (slotGo == null) continue;

            UniversalSocketSpec existing;
            if (!ww.Sockets.TryGetValue(modType, out existing))
            {
                existing = UniversalSocketSpec.Create(modType, Vector3.zero, Vector3.zero, Vector3.one);
            }

            Vector3 curPos = RoundVec(slotGo.transform.localPosition);
            Vector3 curEuler = RoundVec(slotGo.transform.localEulerAngles);
            Vector3 curScale = RoundVec(slotGo.transform.localScale);

            if (_previewFemale)
            {
                Vector3 autoPos = existing.LocalPosition;
                Vector3 autoEuler = existing.LocalEulerAngles;
                Vector3 autoScale = existing.LocalScale;
                if (hasDistinctFemale)
                {
                    UniversalWeaponModPatcher.ComputeFemaleSocketFromGenderDelta(
                        _weaponInstance.transform, maleChild, femaleChild,
                        existing.LocalPosition, existing.LocalEulerAngles, existing.LocalScale,
                        out autoPos, out autoEuler, out autoScale);
                }

                bool differsFromAuto = (curPos - RoundVec(autoPos)).sqrMagnitude > 0.000004f ||
                                       Quaternion.Angle(Quaternion.Euler(curEuler), Quaternion.Euler(autoEuler)) > 0.1f ||
                                       (curScale - RoundVec(autoScale)).sqrMagnitude > 0.000004f;

                if (differsFromAuto)
                {
                    bool changedFem = !existing.HasFemaleOverride ||
                                      (curPos - existing.FemaleLocalPosition).sqrMagnitude > 0.000001f ||
                                      Quaternion.Angle(Quaternion.Euler(curEuler), Quaternion.Euler(existing.FemaleLocalEulerAngles)) > 0.05f ||
                                      (curScale - existing.FemaleLocalScale).sqrMagnitude > 0.000001f;

                    existing.HasFemaleOverride = true;
                    existing.FemaleLocalPosition = curPos;
                    existing.FemaleLocalEulerAngles = curEuler;
                    existing.FemaleLocalScale = curScale;
                    if (changedFem) anyChanged = true;
                }
            }
            else
            {
                bool movedMale = (curPos - existing.LocalPosition).sqrMagnitude > 0.000001f ||
                                 Quaternion.Angle(Quaternion.Euler(curEuler), Quaternion.Euler(existing.LocalEulerAngles)) > 0.05f ||
                                 (curScale - existing.LocalScale).sqrMagnitude > 0.000001f;

                if (movedMale)
                {
                    existing.ModType = modType;
                    existing.LocalPosition = curPos;
                    existing.LocalEulerAngles = curEuler;
                    existing.LocalScale = curScale;
                    existing.HasFemaleOverride = false;
                    anyChanged = true;
                }
            }

            ww.Sockets[modType] = existing;

            // Capture per-mod OFFSET_* if user nudged it via Scene View gizmo.
            GameObject offsetGo;
            string previewModId;
            if (_slotOffsetObjects.TryGetValue(modType, out offsetGo) && offsetGo != null &&
                _slotPreviewModId.TryGetValue(modType, out previewModId) && !string.IsNullOrEmpty(previewModId))
            {
                Vector3 oPos = RoundVec(offsetGo.transform.localPosition);
                Vector3 oEuler = RoundVec(offsetGo.transform.localEulerAngles);
                Vector3 oScale = RoundVec(offsetGo.transform.localScale);

                string oKey = WorkingWeapon.OffsetKey(modType, previewModId);
                UniversalPerModOffset curOff;
                ww.PerModOffsets.TryGetValue(oKey, out curOff);

                Vector3 prevPos = curOff != null
                    ? ((_previewFemale && curOff.HasFemaleOverride) ? curOff.FemalePositionOffset : curOff.PositionOffset)
                    : Vector3.zero;
                Vector3 prevEuler = curOff != null
                    ? ((_previewFemale && curOff.HasFemaleOverride) ? curOff.FemaleEulerOffset : curOff.EulerOffset)
                    : Vector3.zero;
                Vector3 prevScale = curOff != null
                    ? ((_previewFemale && curOff.HasFemaleOverride) ? curOff.FemaleScaleMultiplier : curOff.ScaleMultiplier)
                    : Vector3.one;

                bool offMoved = (oPos - prevPos).sqrMagnitude > 0.000001f ||
                                Quaternion.Angle(Quaternion.Euler(oEuler), Quaternion.Euler(prevEuler)) > 0.05f ||
                                (oScale - prevScale).sqrMagnitude > 0.000001f;

                if (offMoved)
                {
                    if (curOff == null)
                    {
                        curOff = new UniversalPerModOffset
                        {
                            ModType = modType,
                            ModId = previewModId,
                            ScaleMultiplier = Vector3.one,
                            FemaleScaleMultiplier = Vector3.one
                        };
                        ww.PerModOffsets[oKey] = curOff;
                    }

                    if (_previewFemale)
                    {
                        curOff.HasFemaleOverride = true;
                        curOff.FemalePositionOffset = oPos;
                        curOff.FemaleEulerOffset = oEuler;
                        curOff.FemaleScaleMultiplier = oScale;
                    }
                    else
                    {
                        curOff.PositionOffset = oPos;
                        curOff.EulerOffset = oEuler;
                        curOff.ScaleMultiplier = oScale;
                    }

                    if (curOff.IsIdentity())
                    {
                        ww.PerModOffsets.Remove(oKey);
                    }
                    anyChanged = true;
                }
            }
        }

        if (anyChanged)
        {
            ww.Modified = true;
            _hasUnexportedChanges = true;
        }

        if (markCalibrated)
        {
            if (!ww.Calibrated || !ww.Modified) _hasUnexportedChanges = true;
            ww.Modified = true;
            ww.Calibrated = true;
        }
    }

    private void FocusSceneViewOnPreview()
    {
        if (_weaponInstance == null || SceneView.lastActiveSceneView == null) return;
        Bounds b = UniversalWeaponModPatcher.ComputeMaleBoundsInRootSpace(_weaponInstance);
        b.center = _weaponInstance.transform.TransformPoint(b.center);
        b.Expand(0.35f);
        SceneView.lastActiveSceneView.Frame(b, false);
        SceneView.lastActiveSceneView.Repaint();
    }

    // -------------------------------------------------------------------------
    // Individual Per-Mod Rule Evaluation & Manipulation
    // -------------------------------------------------------------------------

    private static bool IsModAllowedInWorkingWeapon(WorkingWeapon ww, DiscoveredMod mod)
    {
        if (ww == null || mod == null) return false;

        UniversalSlotFilterRule rule;
        if (ww.SlotRules.TryGetValue(mod.ModType, out rule) && rule != null && rule.HasAnyRule())
        {
            if (rule.ContainsDenied(mod.ModId)) return false;
            if (rule.ContainsAllowed(mod.ModId)) return true;
            if (rule.UseWhitelistOnly) return false;
        }

        return mod.MatchesNaturally(ww.Discovery.WeaponId, ww.WeaponModFits);
    }

    private static void SetModAllowedInWorkingWeapon(WorkingWeapon ww, DiscoveredMod mod, bool allowed)
    {
        if (ww == null || mod == null) return;

        UniversalSlotFilterRule rule;
        if (!ww.SlotRules.TryGetValue(mod.ModType, out rule) || rule == null)
        {
            rule = new UniversalSlotFilterRule { ModType = mod.ModType };
            ww.SlotRules[mod.ModType] = rule;
        }

        RemoveIgnoreCase(rule.DeniedMods, mod.ModId);
        RemoveIgnoreCase(rule.AllowedMods, mod.ModId);

        if (rule.UseWhitelistOnly)
        {
            if (allowed)
            {
                rule.AllowedMods.Add(mod.ModId);
            }
        }
        else
        {
            bool natural = mod.MatchesNaturally(ww.Discovery.WeaponId, ww.WeaponModFits);
            if (allowed && !natural)
            {
                rule.AllowedMods.Add(mod.ModId);
            }
            else if (!allowed && natural)
            {
                rule.DeniedMods.Add(mod.ModId);
            }
        }

        if (!rule.HasAnyRule())
        {
            ww.SlotRules.Remove(mod.ModType);
        }

        ww.Modified = true;
    }

    private static void RemoveIgnoreCase(List<string> list, string value)
    {
        if (list == null || string.IsNullOrEmpty(value)) return;
        for (int i = list.Count - 1; i >= 0; i--)
        {
            if (string.Equals(list[i], value, StringComparison.OrdinalIgnoreCase))
            {
                list.RemoveAt(i);
            }
        }
    }

    private static bool IsSlotEnabled(WeaponProto.AttachmentType mask, WeaponModType modType)
    {
        WeaponProto.AttachmentType bit = (WeaponProto.AttachmentType)(1 << (int)modType);
        return (mask & bit) != 0;
    }

    private static WeaponProto.AttachmentType SetSlotEnabled(WeaponProto.AttachmentType mask, WeaponModType modType, bool enabled)
    {
        WeaponProto.AttachmentType bit = (WeaponProto.AttachmentType)(1 << (int)modType);
        return enabled ? (mask | bit) : (mask & ~bit);
    }

    private static Vector3 RoundVec(Vector3 v)
    {
        return new Vector3(
            (float)Math.Round(v.x, 3),
            (float)Math.Round(v.y, 3),
            (float)Math.Round(v.z, 3));
    }

    // -------------------------------------------------------------------------
    // JSON Serialization (Draft + Universal Export/Import)
    // -------------------------------------------------------------------------

    private UniversalWeaponModConfigFile BuildConfigFile(bool modifiedOnly)
    {
        UniversalWeaponModConfigFile file = new UniversalWeaponModConfigFile
        {
            SchemaVersion = 1,
            PackName = "UniversalWeaponModConfig"
        };

        for (int i = 0; i < _allWeapons.Count; i++)
        {
            WorkingWeapon w = _allWeapons[i];
            if (modifiedOnly && !w.Modified) continue;

            UniversalWeaponSpec spec = new UniversalWeaponSpec
            {
                WeaponId = w.Discovery.WeaponId,
                SourceTag = w.Discovery.SourceTag,
                SharedGeometryOf = w.SharedGeometryOf ?? "",
                OverrideAttachments = (w.Attachments != w.Discovery.OriginalAttachments),
                Attachments = (int)w.Attachments,
                OverrideWeaponModFits = (w.WeaponModFits != w.Discovery.OriginalWeaponModFits),
                WeaponModFits = (int)w.WeaponModFits,
                Calibrated = w.Calibrated
            };

            for (int s = 0; s < EditableSlots.Length; s++)
            {
                WeaponModType mt = EditableSlots[s];
                UniversalSocketSpec ss;
                if (IsSlotEnabled(w.Attachments, mt) && w.Sockets.TryGetValue(mt, out ss))
                {
                    // Only export sockets that differ from baseline OR belong to a newly added slot OR were calibrated.
                    UniversalSocketSpec orig;
                    bool hadOrig = w.Discovery.OriginalSockets.TryGetValue(mt, out orig);
                    if (!hadOrig || w.Calibrated || !SocketsEqual(ss, orig))
                    {
                        spec.Sockets.Add(ss);
                    }
                }

                UniversalSlotFilterRule rule;
                if (w.SlotRules.TryGetValue(mt, out rule) && rule != null && rule.HasAnyRule())
                {
                    spec.SlotRules.Add(rule);
                }
            }

            foreach (KeyValuePair<string, UniversalPerModOffset> kv in w.PerModOffsets)
            {
                if (kv.Value != null && !kv.Value.IsIdentity())
                {
                    spec.PerModOffsets.Add(kv.Value);
                }
            }

            file.Weapons.Add(spec);
        }

        return file;
    }

    private static bool SocketsEqual(UniversalSocketSpec a, UniversalSocketSpec b)
    {
        if ((a.LocalPosition - b.LocalPosition).sqrMagnitude > 0.000004f) return false;
        if (Quaternion.Angle(Quaternion.Euler(a.LocalEulerAngles), Quaternion.Euler(b.LocalEulerAngles)) > 0.1f) return false;
        if ((a.LocalScale - b.LocalScale).sqrMagnitude > 0.000004f) return false;
        if (a.HasFemaleOverride != b.HasFemaleOverride) return false;
        if (a.HasFemaleOverride)
        {
            if ((a.FemaleLocalPosition - b.FemaleLocalPosition).sqrMagnitude > 0.000004f) return false;
            if (Quaternion.Angle(Quaternion.Euler(a.FemaleLocalEulerAngles), Quaternion.Euler(b.FemaleLocalEulerAngles)) > 0.1f) return false;
            if ((a.FemaleLocalScale - b.FemaleLocalScale).sqrMagnitude > 0.000004f) return false;
        }
        int ca = a.HiddenMeshNames != null ? a.HiddenMeshNames.Count : 0;
        int cb = b.HiddenMeshNames != null ? b.HiddenMeshNames.Count : 0;
        if (ca != cb) return false;
        for (int i = 0; i < ca; i++)
        {
            if (!string.Equals(a.HiddenMeshNames[i], b.HiddenMeshNames[i], StringComparison.OrdinalIgnoreCase)) return false;
        }
        return true;
    }

    private void SaveDraftJson()
    {
        try
        {
            UniversalWeaponModConfigFile file = BuildConfigFile(true);
            string dir = Path.GetDirectoryName(DraftJsonPath);
            if (!string.IsNullOrEmpty(dir) && !Directory.Exists(dir)) Directory.CreateDirectory(dir);
            File.WriteAllText(DraftJsonPath, JsonUtility.ToJson(file, true), Encoding.UTF8);
        }
        catch (Exception ex)
        {
            Debug.LogWarning("[UniversalWeaponAligner] Could not save draft: " + ex.Message);
        }
    }

    private void DeleteDraftJson()
    {
        try
        {
            if (File.Exists(DraftJsonPath)) File.Delete(DraftJsonPath);
        }
        catch (Exception)
        {
        }
    }

    private void TryLoadDraftOverlay()
    {
        if (!File.Exists(DraftJsonPath)) return;
        if (!string.IsNullOrEmpty(_exportJsonPath) && File.Exists(_exportJsonPath) &&
            File.GetLastWriteTimeUtc(_exportJsonPath) >= File.GetLastWriteTimeUtc(DraftJsonPath))
        {
            return;
        }
        if (OverlayConfigJson(DraftJsonPath, true))
        {
            _hasUnexportedChanges = true;
        }
    }

    private bool OverlayConfigJson(string path, bool isDraft)
    {
        if (string.IsNullOrEmpty(path) || !File.Exists(path)) return false;
        try
        {
            string json = File.ReadAllText(path, Encoding.UTF8);
            UniversalWeaponModConfigFile file = JsonUtility.FromJson<UniversalWeaponModConfigFile>(json);
            if (file == null || file.Weapons == null) return false;

            int applied = 0;
            for (int i = 0; i < file.Weapons.Count; i++)
            {
                UniversalWeaponSpec spec = file.Weapons[i];
                if (spec == null || string.IsNullOrEmpty(spec.WeaponId)) continue;

                WorkingWeapon ww;
                if (!_weaponsById.TryGetValue(spec.WeaponId, out ww)) continue;

                ww.Modified = true;
                ww.Calibrated = spec.Calibrated;
                ww.SharedGeometryOf = spec.SharedGeometryOf ?? "";
                if (spec.OverrideAttachments) ww.Attachments = (WeaponProto.AttachmentType)spec.Attachments;
                if (spec.OverrideWeaponModFits) ww.WeaponModFits = (WeaponModProto.WeaponFit)spec.WeaponModFits;

                if (spec.Sockets != null)
                {
                    for (int s = 0; s < spec.Sockets.Count; s++)
                    {
                        UniversalSocketSpec ss = spec.Sockets[s];
                        if (ss.HiddenMeshNames == null) ss.HiddenMeshNames = new List<string>();
                        ww.Sockets[ss.ModType] = ss;
                    }
                }

                if (spec.SlotRules != null)
                {
                    for (int r = 0; r < spec.SlotRules.Count; r++)
                    {
                        UniversalSlotFilterRule rule = spec.SlotRules[r];
                        if (rule != null && rule.HasAnyRule())
                        {
                            if (rule.DeniedMods == null) rule.DeniedMods = new List<string>();
                            if (rule.AllowedMods == null) rule.AllowedMods = new List<string>();
                            ww.SlotRules[rule.ModType] = rule;
                        }
                    }
                }

                if (spec.PerModOffsets != null)
                {
                    for (int o = 0; o < spec.PerModOffsets.Count; o++)
                    {
                        UniversalPerModOffset off = spec.PerModOffsets[o];
                        if (off != null && !string.IsNullOrEmpty(off.ModId) && !off.IsIdentity())
                        {
                            ww.PerModOffsets[WorkingWeapon.OffsetKey(off.ModType, off.ModId)] = off;
                        }
                    }
                }

                applied++;
            }

            if (applied > 0)
            {
                _statusMessage = (isDraft ? "Rascunho restaurado: " : "Configuração carregada de '" + Path.GetFileName(path) + "': ") + applied + " arma(s).";
            }
            return applied > 0;
        }
        catch (Exception ex)
        {
            Debug.LogWarning("[UniversalWeaponAligner] Failed reading JSON '" + path + "': " + ex.Message);
            return false;
        }
    }

    private void ExportConfigJson()
    {
        if (string.IsNullOrEmpty(_exportJsonPath))
        {
            string picked = EditorUtility.SaveFilePanel("Exportar weapon_mods_config.json", "", UniversalWeaponModRegistry.DefaultConfigFileName, "json");
            if (string.IsNullOrEmpty(picked)) return;
            _exportJsonPath = picked;
        }

        SavePreferences();
        UniversalWeaponModConfigFile file = BuildConfigFile(true);
        string dir = Path.GetDirectoryName(_exportJsonPath);
        if (!string.IsNullOrEmpty(dir) && !Directory.Exists(dir))
        {
            Directory.CreateDirectory(dir);
        }

        File.WriteAllText(_exportJsonPath, JsonUtility.ToJson(file, true), Encoding.UTF8);
        _hasUnexportedChanges = false;
        DeleteDraftJson();

        _statusMessage = "Exportado " + file.Weapons.Count + " arma(s) para " + _exportJsonPath + " (" + DateTime.Now.ToString("HH:mm:ss") + ")";
        Debug.Log("[UniversalWeaponAligner] Exported JSON: " + _exportJsonPath);
    }

    // -------------------------------------------------------------------------
    // Editor Window GUI
    // -------------------------------------------------------------------------

    private void OnGUI()
    {
        EditorGUILayout.LabelField("Universal Weapon Mod Aligner (Vanilla + DLC + Mods + Harmony)", EditorStyles.boldLabel);

        // 1. Bundles & Export Paths Foldout
        _showBundlesFoldout = EditorGUILayout.Foldout(_showBundlesFoldout, "Fontes de Bundles & Caminho de Exportação JSON", true, EditorStyles.foldoutHeader);
        if (_showBundlesFoldout)
        {
            EditorGUILayout.BeginVertical("box");

            EditorGUILayout.BeginHorizontal();
            _gameDataDir = EditorGUILayout.TextField("AtomRPG_x64_Data", _gameDataDir);
            if (GUILayout.Button("...", GUILayout.Width(28f)))
            {
                string picked = EditorUtility.OpenFolderPanel("Selecionar pasta AtomRPG_x64_Data", _gameDataDir, "");
                if (!string.IsNullOrEmpty(picked))
                {
                    _gameDataDir = picked;
                    SavePreferences();
                }
            }
            EditorGUILayout.EndHorizontal();

            EditorGUILayout.BeginHorizontal();
            EditorGUILayout.LabelField("Bundles de Mods Extras (" + _modBundlePaths.Count + ")", EditorStyles.miniBoldLabel);
            if (GUILayout.Button("+ Adicionar Bundle", GUILayout.Width(125f)))
            {
                string picked = EditorUtility.OpenFilePanel("Selecionar AssetBundle de Mod (ex.: phenomenon_resources)", "", "");
                if (!string.IsNullOrEmpty(picked) && !_modBundlePaths.Contains(picked))
                {
                    _modBundlePaths.Add(picked);
                    SavePreferences();
                }
            }
            if (GUILayout.Button("Auto Workshop", GUILayout.Width(105f)))
            {
                AutoDetectWorkshopModBundles();
            }
            EditorGUILayout.EndHorizontal();

            for (int i = 0; i < _modBundlePaths.Count; i++)
            {
                EditorGUILayout.BeginHorizontal();
                _modBundlePaths[i] = EditorGUILayout.TextField(_modBundlePaths[i]);
                if (GUILayout.Button("X", GUILayout.Width(24f)))
                {
                    _modBundlePaths.RemoveAt(i);
                    SavePreferences();
                    break;
                }
                EditorGUILayout.EndHorizontal();
            }

            EditorGUILayout.Space(2f);
            EditorGUILayout.BeginHorizontal();
            _exportJsonPath = EditorGUILayout.TextField("Arquivo JSON Export", _exportJsonPath);
            if (GUILayout.Button("...", GUILayout.Width(28f)))
            {
                string startDir = string.IsNullOrEmpty(_exportJsonPath) ? "" : Path.GetDirectoryName(_exportJsonPath);
                string picked = EditorUtility.SaveFilePanel("Salvar weapon_mods_config.json", startDir, UniversalWeaponModRegistry.DefaultConfigFileName, "json");
                if (!string.IsNullOrEmpty(picked))
                {
                    _exportJsonPath = picked;
                    SavePreferences();
                }
            }
            EditorGUILayout.EndHorizontal();

            EditorGUILayout.EndVertical();
        }

        // Load / Close / Import toolbar
        EditorGUILayout.BeginHorizontal();
        if (GUILayout.Button(BundlesLoaded ? "Recarregar Bundles" : "Carregar Bundles & Abrir Preview 3D", GUILayout.Height(26f)))
        {
            LoadAllBundlesAndDiscover();
        }
        if (BundlesLoaded && GUILayout.Button("Importar JSON...", GUILayout.Width(110f), GUILayout.Height(26f)))
        {
            string picked = EditorUtility.OpenFilePanel("Importar weapon_mods_config.json", "", "json");
            if (!string.IsNullOrEmpty(picked))
            {
                CaptureSceneIntoWorkingWeapon(false);
                if (OverlayConfigJson(picked, false))
                {
                    _hasUnexportedChanges = true;
                    RebuildVisibleList();
                    SpawnCurrentWeaponPreview();
                }
            }
        }
        if (BundlesLoaded && GUILayout.Button("Fechar Preview", GUILayout.Width(105f), GUILayout.Height(26f)))
        {
            CaptureSceneIntoWorkingWeapon(false);
            if (_hasUnexportedChanges) SaveDraftJson();
            CleanupPreview();
            UnloadAllBundles();
        }
        EditorGUILayout.EndHorizontal();

        if (!string.IsNullOrEmpty(_statusMessage))
        {
            EditorGUILayout.HelpBox(_statusMessage, MessageType.Info);
        }

        if (!BundlesLoaded)
        {
            EditorGUILayout.HelpBox(
                "1. Aponte a pasta 'AtomRPG_x64_Data' do jogo (e adicione bundles de mods extras se desejar).\n" +
                "2. Clique em 'Carregar Bundles & Abrir Preview 3D' para descobrir TODAS as armas e acessórios do jogo.\n" +
                "3. Alinhe slots no Scene View, ligue/desligue acessórios individuais por arma e exporte para 'weapon_mods_config.json' — pronto para jogar sem recompilar C#!",
                MessageType.None);
            return;
        }

        EditorGUILayout.Space(4f);

        // 2. Source Filter + Search Bar
        int editedCount = _allWeapons.Count(w => w.Modified);
        int calibratedCount = _allWeapons.Count(w => w.Calibrated);
        EditorGUILayout.LabelField(
            string.Format(CultureInfo.InvariantCulture, "Catálogo: {0} exibidas / {1} total  |  Editadas: {2}  |  Calibradas: {3}",
                _visibleIndices.Count, _allWeapons.Count, editedCount, calibratedCount),
            EditorStyles.boldLabel);

        int newFilter = GUILayout.Toolbar(_sourceFilterIndex, SourceFilterLabels);
        if (newFilter != _sourceFilterIndex)
        {
            CaptureSceneIntoWorkingWeapon(false);
            _sourceFilterIndex = newFilter;
            RebuildVisibleList();
            SpawnCurrentWeaponPreview();
        }

        EditorGUILayout.BeginHorizontal();
        string newSearch = EditorGUILayout.TextField("Buscar arma", _searchQuery);
        if (GUILayout.Button("X", GUILayout.Width(24f)))
        {
            newSearch = "";
            GUI.FocusControl(null);
        }
        if (newSearch != _searchQuery)
        {
            CaptureSceneIntoWorkingWeapon(false);
            _searchQuery = newSearch;
            RebuildVisibleList();
            SpawnCurrentWeaponPreview();
        }
        EditorGUILayout.EndHorizontal();

        if (_visibleIndices.Count == 0)
        {
            EditorGUILayout.HelpBox("Nenhuma arma corresponde ao filtro/busca atual.", MessageType.Warning);
            return;
        }

        // Weapon dropdown navigation
        string[] dropdownLabels = _visibleIndices.Select(idx =>
        {
            WorkingWeapon w = _allWeapons[idx];
            string status = w.Calibrated ? "[OK] " : (w.Modified ? "[EDIT] " : "");
            string rulesTag = w.SlotRules.Count > 0 ? " [FILTRO]" : "";
            return status + "[" + w.Discovery.SourceTag + "] " + w.Discovery.WeaponId + " (" + w.WeaponModFits + ")" + rulesTag;
        }).ToArray();

        EditorGUILayout.BeginHorizontal();
        if (GUILayout.Button("← Anterior", GUILayout.Width(82f)))
        {
            SwitchWeapon((_selectedVisiblePos - 1 + _visibleIndices.Count) % _visibleIndices.Count);
        }

        int newPos = EditorGUILayout.Popup(_selectedVisiblePos, dropdownLabels);
        if (newPos != _selectedVisiblePos)
        {
            SwitchWeapon(newPos);
        }

        if (GUILayout.Button("Próxima →", GUILayout.Width(82f)))
        {
            SwitchWeapon((_selectedVisiblePos + 1) % _visibleIndices.Count);
        }
        EditorGUILayout.EndHorizontal();

        WorkingWeapon ww = CurrentWeapon;
        if (ww == null) return;

        // Gender & Camera toolbar
        EditorGUILayout.BeginHorizontal();
        bool hasFemale = false;
        if (_weaponInstance != null)
        {
            Transform mc;
            Transform fc;
            UniversalWeaponModPatcher.FindGenderChildren(_weaponInstance.transform, out mc, out fc);
            hasFemale = UniversalWeaponModPatcher.HasDistinctGenderDelta(mc, fc);
        }

        GUI.enabled = hasFemale;
        int genderIdx = _previewFemale ? 1 : 0;
        int newGenderIdx = GUILayout.Toolbar(genderIdx, new[] { "Malha Masculina", "Malha Feminina (Auto-Offset)" });
        if (newGenderIdx != genderIdx)
        {
            CaptureSceneIntoWorkingWeapon(false);
            _previewFemale = newGenderIdx == 1;
            ApplyGenderPreviewVisibility();
            RebuildSlotPreviewObjects(ww);
        }
        GUI.enabled = true;

        if (GUILayout.Button("Focar (F)", GUILayout.Width(72f)))
        {
            FocusSceneViewOnPreview();
        }
        EditorGUILayout.EndHorizontal();

        // WeaponFit flags + Copy sockets + Reset to original
        EditorGUILayout.Space(4f);
        EditorGUILayout.BeginHorizontal();
        WeaponModProto.WeaponFit newFit = (WeaponModProto.WeaponFit)EditorGUILayout.EnumFlagsField("Categoria (WeaponFit)", ww.WeaponModFits);
        if (newFit != ww.WeaponModFits)
        {
            ww.WeaponModFits = newFit;
            ww.Modified = true;
            _hasUnexportedChanges = true;
            RebuildSlotPreviewObjects(ww);
            SaveDraftJson();
        }
        if (ww.Modified && GUILayout.Button("Resetar Arma", GUILayout.Width(96f)))
        {
            if (EditorUtility.DisplayDialog("Resetar Arma", "Descartar todas as alterações de '" + ww.Discovery.WeaponId + "' e voltar ao original?", "Resetar", "Cancelar"))
            {
                ResetWorkingWeaponToBaseline(ww);
                RebuildSlotPreviewObjects(ww);
                SaveDraftJson();
            }
        }
        EditorGUILayout.EndHorizontal();

        EditorGUILayout.BeginHorizontal();
        string[] allNames = _allWeapons.Select(w => w.Discovery.WeaponId).ToArray();
        _copyFromIndex = Mathf.Clamp(_copyFromIndex, 0, Math.Max(0, allNames.Length - 1));
        _copyFromIndex = EditorGUILayout.Popup("Copiar sockets de", _copyFromIndex, allNames);
        if (GUILayout.Button("Copiar", GUILayout.Width(64f)) && allNames.Length > 0)
        {
            CaptureSceneIntoWorkingWeapon(false);
            WorkingWeapon donor = _allWeapons[_copyFromIndex];
            if (donor != null && donor != ww)
            {
                EnsurePrefabBaselineLoaded(donor);
                foreach (KeyValuePair<WeaponModType, UniversalSocketSpec> kv in donor.Sockets)
                {
                    if (IsSlotEnabled(ww.Attachments, kv.Key))
                    {
                        UniversalSocketSpec copied = kv.Value;
                        copied.HasFemaleOverride = false;
                        copied.HiddenMeshNames = new List<string>();
                        ww.Sockets[kv.Key] = copied;
                    }
                }
                ww.Modified = true;
                _hasUnexportedChanges = true;
                RebuildSlotPreviewObjects(ww);
                SaveDraftJson();
                _statusMessage = "Sockets copiados de '" + donor.Discovery.WeaponId + "' para '" + ww.Discovery.WeaponId + "'.";
            }
        }
        EditorGUILayout.EndHorizontal();

        // 3. Slots List (with Individual Per-Mod Filters, Offsets & Hidden Meshes)
        EditorGUILayout.Space(6f);
        EditorGUILayout.BeginHorizontal();
        EditorGUILayout.LabelField("Slots de Acessórios (apenas SOCKET_* / OFFSET_* são movíveis):", EditorStyles.boldLabel);
        _showNumericFields = GUILayout.Toggle(_showNumericFields, "Campos Numéricos", GUILayout.Width(130f));
        EditorGUILayout.EndHorizontal();

        _scrollPos = EditorGUILayout.BeginScrollView(_scrollPos);
        for (int i = 0; i < EditableSlots.Length; i++)
        {
            DrawSlotSection(ww, EditableSlots[i]);
        }
        EditorGUILayout.EndScrollView();

        // 4. Bottom Save & Export Buttons
        EditorGUILayout.Space(6f);
        EditorGUILayout.BeginHorizontal();
        if (GUILayout.Button("Salvar Arma (Rascunho)", GUILayout.Height(28f)))
        {
            CaptureSceneIntoWorkingWeapon(true);
            _savedSelectedWeaponId = ww.Discovery.WeaponId;
            SaveDraftJson();
            _statusMessage = "Arma '" + ww.Discovery.WeaponId + "' salva no rascunho!";
        }
        if (GUILayout.Button("Salvar & Próxima →", GUILayout.Height(28f)))
        {
            CaptureSceneIntoWorkingWeapon(true);
            SaveDraftJson();
            SwitchWeapon((_selectedVisiblePos + 1) % _visibleIndices.Count);
        }
        EditorGUILayout.EndHorizontal();

        EditorGUILayout.Space(3f);
        Color prevBg = GUI.backgroundColor;
        if (_hasUnexportedChanges) GUI.backgroundColor = new Color(0.55f, 0.95f, 0.55f);
        string exportLabel = _hasUnexportedChanges
            ? "Exportar JSON (" + editedCount + " armas) — Pronto para Jogar! *"
            : "Exportar JSON (" + editedCount + " armas) — Pronto para Jogar!";
        if (GUILayout.Button(exportLabel, GUILayout.Height(32f)))
        {
            CaptureSceneIntoWorkingWeapon(false);
            ExportConfigJson();
        }
        GUI.backgroundColor = prevBg;
    }

    private void SwitchWeapon(int newVisiblePos)
    {
        CaptureSceneIntoWorkingWeapon(false);
        if (_hasUnexportedChanges) SaveDraftJson();
        _previewFemale = false;
        _selectedVisiblePos = newVisiblePos;
        _savedSelectedWeaponId = CurrentWeapon != null ? CurrentWeapon.Discovery.WeaponId : null;
        SpawnCurrentWeaponPreview();
    }

    private void ResetWorkingWeaponToBaseline(WorkingWeapon ww)
    {
        ww.Modified = false;
        ww.Calibrated = false;
        ww.SharedGeometryOf = "";
        ww.Attachments = ww.Discovery.OriginalAttachments;
        ww.WeaponModFits = ww.Discovery.OriginalWeaponModFits;
        ww.Sockets.Clear();
        foreach (KeyValuePair<WeaponModType, UniversalSocketSpec> kv in ww.Discovery.OriginalSockets)
        {
            ww.Sockets[kv.Key] = kv.Value;
        }
        ww.SlotRules.Clear();
        ww.PerModOffsets.Clear();
        _hasUnexportedChanges = true;
        _statusMessage = "Arma '" + ww.Discovery.WeaponId + "' restaurada para o padrão original.";
    }

    private void DrawSlotSection(WorkingWeapon ww, WeaponModType modType)
    {
        bool enabled = IsSlotEnabled(ww.Attachments, modType);
        GameObject checkSlotObj;
        GameObject checkOffObj;
        bool isSelectedSlot = enabled &&
                              ((_slotObjects.TryGetValue(modType, out checkSlotObj) && checkSlotObj != null && Selection.activeGameObject == checkSlotObj) ||
                               (_slotOffsetObjects.TryGetValue(modType, out checkOffObj) && checkOffObj != null && Selection.activeGameObject == checkOffObj));

        Color prevBg = GUI.backgroundColor;
        if (isSelectedSlot) GUI.backgroundColor = new Color(1f, 0.96f, 0.72f);
        EditorGUILayout.BeginVertical("box");
        GUI.backgroundColor = prevBg;

        // Slot header row
        EditorGUILayout.BeginHorizontal();
        bool newEnabled = EditorGUILayout.ToggleLeft(modType.ToString(), enabled, EditorStyles.boldLabel, GUILayout.Width(105f));
        if (newEnabled != enabled)
        {
            CaptureSceneIntoWorkingWeapon(false);
            ww.Attachments = SetSlotEnabled(ww.Attachments, modType, newEnabled);
            ww.Modified = true;
            _hasUnexportedChanges = true;
            RebuildSlotPreviewObjects(ww);
            SaveDraftJson();
            enabled = newEnabled;
        }

        if (enabled)
        {
            List<DiscoveredMod> allSlotMods = _modsByType.ContainsKey(modType) ? _modsByType[modType] : new List<DiscoveredMod>();
            List<DiscoveredMod> previewCandidates = allSlotMods.Where(m => IsModAllowedInWorkingWeapon(ww, m)).ToList();
            if (previewCandidates.Count == 0) previewCandidates = allSlotMods;

            if (previewCandidates.Count > 0)
            {
                string curPreview = ResolvePreviewModId(ww, modType);
                string[] labels = previewCandidates.Select(m => m.ModId).ToArray();
                int curIdx = Math.Max(0, Array.FindIndex(labels, s => string.Equals(s, curPreview, StringComparison.OrdinalIgnoreCase)));
                int nextIdx = EditorGUILayout.Popup(curIdx, labels, GUILayout.MinWidth(110f));
                if (nextIdx != curIdx)
                {
                    CaptureSceneIntoWorkingWeapon(false);
                    _slotPreviewModId[modType] = labels[nextIdx];
                    RebuildSlotPreviewObjects(ww);
                }
            }

            bool vis = !_slotVisible.ContainsKey(modType) || _slotVisible[modType];
            bool newVis = GUILayout.Toggle(vis, "Ver", "Button", GUILayout.Width(34f));
            if (newVis != vis)
            {
                _slotVisible[modType] = newVis;
                GameObject sg;
                if (_slotObjects.TryGetValue(modType, out sg) && sg != null) sg.SetActive(newVis);
                ApplyHiddenMeshPreview(ww);
            }

            if (GUILayout.Button("Sel.", GUILayout.Width(34f)))
            {
                GameObject sg;
                if (_slotObjects.TryGetValue(modType, out sg) && sg != null)
                {
                    Selection.objects = new UnityEngine.Object[] { sg };
                    Selection.activeGameObject = sg;
                    if (Tools.current == Tool.None || Tools.current == Tool.View) Tools.current = Tool.Move;
                }
            }

            if (GUILayout.Button("Auto", GUILayout.Width(40f)))
            {
                CaptureSceneIntoWorkingWeapon(false);
                WeaponLink wl = _weaponInstance != null
                    ? (_weaponInstance.GetComponent<WeaponLink>() ?? _weaponInstance.GetComponentInChildren<WeaponLink>(true))
                    : null;
                ww.Sockets[modType] = UniversalWeaponModPatcher.EstimateDefaultSocket(_weaponInstance, wl, ww.WeaponModFits, modType);
                ww.Modified = true;
                _hasUnexportedChanges = true;
                RebuildSlotPreviewObjects(ww);
                SaveDraftJson();
            }

            if (ww.Discovery.OriginalSockets.ContainsKey(modType) && GUILayout.Button("Orig.", GUILayout.Width(40f)))
            {
                CaptureSceneIntoWorkingWeapon(false);
                ww.Sockets[modType] = ww.Discovery.OriginalSockets[modType];
                ww.Modified = true;
                _hasUnexportedChanges = true;
                RebuildSlotPreviewObjects(ww);
                SaveDraftJson();
            }
        }
        EditorGUILayout.EndHorizontal();

        if (!enabled)
        {
            EditorGUILayout.EndVertical();
            return;
        }

        // Socket transform fields
        GameObject slotObj;
        if (_slotObjects.TryGetValue(modType, out slotObj) && slotObj != null)
        {
            if (_showNumericFields)
            {
                float prevLabelWidth = EditorGUIUtility.labelWidth;
                EditorGUIUtility.labelWidth = 34f;
                EditorGUI.BeginChangeCheck();
                Vector3 newLp = EditorGUILayout.Vector3Field("Pos", slotObj.transform.localPosition);
                Vector3 newLe = EditorGUILayout.Vector3Field("Rot", slotObj.transform.localEulerAngles);
                Vector3 newLs = EditorGUILayout.Vector3Field("Esc", slotObj.transform.localScale);
                if (EditorGUI.EndChangeCheck())
                {
                    Undo.RecordObject(slotObj.transform, "Align " + modType);
                    slotObj.transform.localPosition = newLp;
                    slotObj.transform.localEulerAngles = newLe;
                    slotObj.transform.localScale = newLs;
                    CaptureSceneIntoWorkingWeapon(false);
                    SceneView.RepaintAll();
                }
                EditorGUIUtility.labelWidth = prevLabelWidth;
            }
            else
            {
                Vector3 lp = slotObj.transform.localPosition;
                Vector3 le = slotObj.transform.localEulerAngles;
                Vector3 ls = slotObj.transform.localScale;
                EditorGUILayout.LabelField(
                    string.Format(CultureInfo.InvariantCulture, "  Pos({0:F3}, {1:F3}, {2:F3})  Rot({3:F1}, {4:F1}, {5:F1})  Esc({6:F2}, {7:F2}, {8:F2})",
                        lp.x, lp.y, lp.z, le.x, le.y, le.z, ls.x, ls.y, ls.z),
                    EditorStyles.miniLabel);
            }
        }

        // Individual Per-Mod Compatibility Filter Foldout
        DrawIndividualModsFoldout(ww, modType);

        // Hidden Meshes Foldout
        DrawHiddenMeshesFoldout(ww, modType);

        EditorGUILayout.EndVertical();
    }

    private void DrawIndividualModsFoldout(WorkingWeapon ww, WeaponModType modType)
    {
        List<DiscoveredMod> allSlotMods;
        if (!_modsByType.TryGetValue(modType, out allSlotMods) || allSlotMods.Count == 0)
        {
            return;
        }

        int allowedCount = 0;
        for (int i = 0; i < allSlotMods.Count; i++)
        {
            if (IsModAllowedInWorkingWeapon(ww, allSlotMods[i])) allowedCount++;
        }

        UniversalSlotFilterRule rule;
        bool hasRule = ww.SlotRules.TryGetValue(modType, out rule) && rule != null && rule.HasAnyRule();
        string foldLabel = "Acessórios Individuais (" + allowedCount + " ativos)" +
                           (hasRule ? (rule.UseWhitelistOnly ? "  [WHITELIST]" : "  [FILTRADO]") : "");

        bool expanded = _slotShowModsFoldout.ContainsKey(modType) && _slotShowModsFoldout[modType];
        expanded = EditorGUILayout.Foldout(expanded, foldLabel, true);
        _slotShowModsFoldout[modType] = expanded;
        if (!expanded) return;

        EditorGUI.indentLevel++;
        EditorGUILayout.BeginVertical("helpbox");

        // Mode & quick action bar
        EditorGUILayout.BeginHorizontal();
        bool isWhitelist = rule != null && rule.UseWhitelistOnly;
        bool newWhitelist = EditorGUILayout.ToggleLeft("Somente Marcados (Whitelist)", isWhitelist, GUILayout.Width(195f));
        if (newWhitelist != isWhitelist)
        {
            if (rule == null)
            {
                rule = new UniversalSlotFilterRule { ModType = modType };
                ww.SlotRules[modType] = rule;
            }
            if (newWhitelist)
            {
                // Seed AllowedMods with currently enabled mods so switching to whitelist keeps current selection.
                List<string> currentAllowed = new List<string>();
                for (int i = 0; i < allSlotMods.Count; i++)
                {
                    if (IsModAllowedInWorkingWeapon(ww, allSlotMods[i]))
                    {
                        currentAllowed.Add(allSlotMods[i].ModId);
                    }
                }
                rule.UseWhitelistOnly = true;
                rule.DeniedMods.Clear();
                rule.AllowedMods = currentAllowed;
            }
            else
            {
                rule.UseWhitelistOnly = false;
                if (!rule.HasAnyRule()) ww.SlotRules.Remove(modType);
            }
            ww.Modified = true;
            _hasUnexportedChanges = true;
            SaveDraftJson();
        }

        string curPreview = ResolvePreviewModId(ww, modType);
        if (!string.IsNullOrEmpty(curPreview) && GUILayout.Button("Só o Preview Atual", GUILayout.Width(122f)))
        {
            UniversalSlotFilterRule wlRule = new UniversalSlotFilterRule
            {
                ModType = modType,
                UseWhitelistOnly = true
            };
            wlRule.AllowedMods.Add(curPreview);
            ww.SlotRules[modType] = wlRule;
            ww.Modified = true;
            _hasUnexportedChanges = true;
            SaveDraftJson();
            _statusMessage = ww.Discovery.WeaponId + " (" + modType + ") restrito apenas a '" + curPreview + "'!";
        }

        if (hasRule && GUILayout.Button("Resetar", GUILayout.Width(60f)))
        {
            ww.SlotRules.Remove(modType);
            ww.Modified = true;
            _hasUnexportedChanges = true;
            SaveDraftJson();
        }
        EditorGUILayout.EndHorizontal();

        bool showOther = (_slotShowOtherGroupMods.ContainsKey(modType) && _slotShowOtherGroupMods[modType]) || ww.WeaponModFits == 0;
        if (ww.WeaponModFits == 0)
        {
            EditorGUILayout.HelpBox(
                "Esta arma está com Categoria (WeaponFit) = Nothing. Selecione uma categoria acima ou marque os acessórios individuais desejados abaixo.",
                MessageType.None);
        }
        else
        {
            showOther = EditorGUILayout.ToggleLeft("Mostrar acessórios de outros grupos (permitir cross-group)", showOther);
            _slotShowOtherGroupMods[modType] = showOther;
        }

        for (int i = 0; i < allSlotMods.Count; i++)
        {
            DiscoveredMod mod = allSlotMods[i];
            bool natural = mod.MatchesNaturally(ww.Discovery.WeaponId, ww.WeaponModFits);
            bool curAllowed = IsModAllowedInWorkingWeapon(ww, mod);

            if (!showOther && !natural && !curAllowed)
            {
                continue;
            }

            string oKey = WorkingWeapon.OffsetKey(modType, mod.ModId);
            UniversalPerModOffset curOff;
            bool hasOffset = ww.PerModOffsets.TryGetValue(oKey, out curOff) && curOff != null && !curOff.IsIdentity();
            bool isPreviewing = string.Equals(curPreview, mod.ModId, StringComparison.OrdinalIgnoreCase);

            EditorGUILayout.BeginHorizontal();
            string modLabel = mod.ModId + (natural ? "" : " [Outro Grupo]") + (hasOffset ? " [Offset]" : "");
            bool nextAllowed = EditorGUILayout.ToggleLeft(modLabel, curAllowed);
            if (nextAllowed != curAllowed)
            {
                SetModAllowedInWorkingWeapon(ww, mod, nextAllowed);
                _hasUnexportedChanges = true;
                SaveDraftJson();
            }

            if (GUILayout.Button(isPreviewing ? "• Ver" : "Ver", GUILayout.Width(44f)))
            {
                CaptureSceneIntoWorkingWeapon(false);
                _slotPreviewModId[modType] = mod.ModId;
                RebuildSlotPreviewObjects(ww);
            }

            bool offOpen = _modOffsetFoldout.ContainsKey(oKey) && _modOffsetFoldout[oKey];
            bool nextOffOpen = GUILayout.Toggle(offOpen, "Offset", "Button", GUILayout.Width(50f));
            if (nextOffOpen != offOpen)
            {
                _modOffsetFoldout[oKey] = nextOffOpen;
                if (nextOffOpen && !isPreviewing)
                {
                    CaptureSceneIntoWorkingWeapon(false);
                    _slotPreviewModId[modType] = mod.ModId;
                    RebuildSlotPreviewObjects(ww);
                }
            }
            EditorGUILayout.EndHorizontal();

            if (nextOffOpen)
            {
                DrawPerModOffsetEditor(ww, modType, mod.ModId, oKey);
            }
        }

        EditorGUILayout.EndVertical();
        EditorGUI.indentLevel--;
    }

    private void DrawPerModOffsetEditor(WorkingWeapon ww, WeaponModType modType, string modId, string oKey)
    {
        EditorGUILayout.BeginVertical("box");
        EditorGUILayout.BeginHorizontal();
        EditorGUILayout.LabelField("Ajuste Fino Exclusivo: " + modId + (_previewFemale ? " (Feminina)" : " (Masculina)"), EditorStyles.miniBoldLabel);

        GameObject offGo;
        if (_slotOffsetObjects.TryGetValue(modType, out offGo) && offGo != null &&
            string.Equals(_slotPreviewModId.ContainsKey(modType) ? _slotPreviewModId[modType] : "", modId, StringComparison.OrdinalIgnoreCase))
        {
            if (GUILayout.Button("Sel. Gizmo", GUILayout.Width(74f)))
            {
                Selection.objects = new UnityEngine.Object[] { offGo };
                Selection.activeGameObject = offGo;
                if (Tools.current == Tool.None || Tools.current == Tool.View) Tools.current = Tool.Move;
            }
        }

        if (GUILayout.Button("Zerar", GUILayout.Width(48f)))
        {
            ww.PerModOffsets.Remove(oKey);
            ww.Modified = true;
            _hasUnexportedChanges = true;
            RebuildSlotPreviewObjects(ww);
            SaveDraftJson();
        }
        EditorGUILayout.EndHorizontal();

        UniversalPerModOffset off;
        ww.PerModOffsets.TryGetValue(oKey, out off);

        Vector3 curPos = off != null ? ((_previewFemale && off.HasFemaleOverride) ? off.FemalePositionOffset : off.PositionOffset) : Vector3.zero;
        Vector3 curRot = off != null ? ((_previewFemale && off.HasFemaleOverride) ? off.FemaleEulerOffset : off.EulerOffset) : Vector3.zero;
        Vector3 curScale = off != null ? ((_previewFemale && off.HasFemaleOverride) ? off.FemaleScaleMultiplier : off.ScaleMultiplier) : Vector3.one;

        float prevLW = EditorGUIUtility.labelWidth;
        EditorGUIUtility.labelWidth = 42f;
        EditorGUI.BeginChangeCheck();
        Vector3 nPos = EditorGUILayout.Vector3Field("ΔPos", curPos);
        Vector3 nRot = EditorGUILayout.Vector3Field("ΔRot", curRot);
        Vector3 nScale = EditorGUILayout.Vector3Field("×Esc", curScale);
        if (EditorGUI.EndChangeCheck())
        {
            if (off == null)
            {
                off = new UniversalPerModOffset
                {
                    ModType = modType,
                    ModId = modId,
                    ScaleMultiplier = Vector3.one,
                    FemaleScaleMultiplier = Vector3.one
                };
                ww.PerModOffsets[oKey] = off;
            }

            if (_previewFemale)
            {
                off.HasFemaleOverride = true;
                off.FemalePositionOffset = RoundVec(nPos);
                off.FemaleEulerOffset = RoundVec(nRot);
                off.FemaleScaleMultiplier = RoundVec(nScale);
            }
            else
            {
                off.PositionOffset = RoundVec(nPos);
                off.EulerOffset = RoundVec(nRot);
                off.ScaleMultiplier = RoundVec(nScale);
            }

            if (off.IsIdentity()) ww.PerModOffsets.Remove(oKey);
            ww.Modified = true;
            _hasUnexportedChanges = true;
            RebuildSlotPreviewObjects(ww);
            SaveDraftJson();
        }
        EditorGUIUtility.labelWidth = prevLW;
        EditorGUILayout.EndVertical();
    }

    private void DrawHiddenMeshesFoldout(WorkingWeapon ww, WeaponModType modType)
    {
        if (_currentWeaponMeshPaths.Count == 0) return;

        UniversalSocketSpec ss;
        if (!ww.Sockets.TryGetValue(modType, out ss)) return;
        int hiddenCount = ss.HiddenMeshNames != null ? ss.HiddenMeshNames.Count : 0;

        bool expanded = _slotShowHiddenFoldout.ContainsKey(modType) && _slotShowHiddenFoldout[modType];
        expanded = EditorGUILayout.Foldout(expanded, "Malhas Escondidas ao Equipar (" + hiddenCount + ")", true);
        _slotShowHiddenFoldout[modType] = expanded;
        if (!expanded) return;

        EditorGUI.indentLevel++;
        EditorGUILayout.BeginVertical("helpbox");
        if (ss.HiddenMeshNames == null) ss.HiddenMeshNames = new List<string>();

        bool changed = false;
        for (int i = 0; i < _currentWeaponMeshPaths.Count; i++)
        {
            string path = _currentWeaponMeshPaths[i];
            bool isHidden = UniversalSlotFilterRule.ContainsIgnoreCase(ss.HiddenMeshNames, path);
            bool nextHidden = EditorGUILayout.ToggleLeft(path, isHidden);
            if (nextHidden != isHidden)
            {
                if (nextHidden) ss.HiddenMeshNames.Add(path);
                else RemoveIgnoreCase(ss.HiddenMeshNames, path);
                changed = true;
            }
        }

        if (changed)
        {
            ww.Sockets[modType] = ss;
            ww.Modified = true;
            _hasUnexportedChanges = true;
            ApplyHiddenMeshPreview(ww);
            SaveDraftJson();
        }

        EditorGUILayout.EndVertical();
        EditorGUI.indentLevel--;
    }
}
#endif
