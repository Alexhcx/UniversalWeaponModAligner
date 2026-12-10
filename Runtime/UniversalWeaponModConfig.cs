using System;
using System.Collections.Generic;
using System.IO;
using System.Text;
using UnityEngine;

namespace UniversalWeaponModFramework
{
    /// <summary>
    /// Per-slot local transform specification in weapon prefab root space.
    /// Female socket transforms are auto-computed at runtime from the prefab's GenderLink male/female
    /// delta unless HasFemaleOverride is true.
    /// </summary>
    [Serializable]
    public struct UniversalSocketSpec
    {
        public WeaponModType ModType;
        public Vector3 LocalPosition;
        public Vector3 LocalEulerAngles;
        public Vector3 LocalScale;
        public bool HasFemaleOverride;
        public Vector3 FemaleLocalPosition;
        public Vector3 FemaleLocalEulerAngles;
        public Vector3 FemaleLocalScale;
        public List<string> HiddenMeshNames;

        public static UniversalSocketSpec Create(
            WeaponModType modType,
            Vector3 localPosition,
            Vector3 localEulerAngles,
            Vector3 localScale)
        {
            UniversalSocketSpec spec = new UniversalSocketSpec();
            spec.ModType = modType;
            spec.LocalPosition = localPosition;
            spec.LocalEulerAngles = localEulerAngles;
            spec.LocalScale = localScale;
            spec.HasFemaleOverride = false;
            spec.FemaleLocalPosition = Vector3.zero;
            spec.FemaleLocalEulerAngles = Vector3.zero;
            spec.FemaleLocalScale = Vector3.one;
            spec.HiddenMeshNames = new List<string>();
            return spec;
        }
    }

    /// <summary>
    /// Individual per-attachment compatibility filter for one slot on a weapon.
    /// - When UseWhitelistOnly is false (default): weapon uses its normal WeaponFit group,
    ///   minus any mod listed in DeniedMods, plus any mod listed in AllowedMods (including cross-group mods).
    /// - When UseWhitelistOnly is true: ONLY mods explicitly listed in AllowedMods are accepted for this slot.
    /// </summary>
    [Serializable]
    public sealed class UniversalSlotFilterRule
    {
        public WeaponModType ModType;
        public bool UseWhitelistOnly;
        public List<string> DeniedMods = new List<string>();
        public List<string> AllowedMods = new List<string>();

        public bool HasAnyRule()
        {
            if (UseWhitelistOnly) return true;
            if (DeniedMods != null && DeniedMods.Count > 0) return true;
            if (AllowedMods != null && AllowedMods.Count > 0) return true;
            return false;
        }

        public bool ContainsDenied(string modId)
        {
            return ContainsIgnoreCase(DeniedMods, modId);
        }

        public bool ContainsAllowed(string modId)
        {
            return ContainsIgnoreCase(AllowedMods, modId);
        }

        public static bool ContainsIgnoreCase(List<string> list, string value)
        {
            if (list == null || string.IsNullOrEmpty(value)) return false;
            for (int i = 0; i < list.Count; i++)
            {
                if (string.Equals(list[i], value, StringComparison.OrdinalIgnoreCase))
                {
                    return true;
                }
            }
            return false;
        }
    }

    /// <summary>
    /// Optional per-attachment fine-tuning offset applied on top of a slot's socket transform
    /// when a specific WeaponModProto (e.g. "sight8x") is installed on a weapon.
    /// </summary>
    [Serializable]
    public sealed class UniversalPerModOffset
    {
        public WeaponModType ModType;
        public string ModId;
        public Vector3 PositionOffset;
        public Vector3 EulerOffset;
        public Vector3 ScaleMultiplier = Vector3.one;
        public bool HasFemaleOverride;
        public Vector3 FemalePositionOffset;
        public Vector3 FemaleEulerOffset;
        public Vector3 FemaleScaleMultiplier = Vector3.one;

        public bool IsIdentity()
        {
            bool maleId = PositionOffset.sqrMagnitude < 0.000001f &&
                          EulerOffset.sqrMagnitude < 0.0001f &&
                          (ScaleMultiplier - Vector3.one).sqrMagnitude < 0.000001f;
            if (!HasFemaleOverride) return maleId;
            bool femId = FemalePositionOffset.sqrMagnitude < 0.000001f &&
                         FemaleEulerOffset.sqrMagnitude < 0.0001f &&
                         (FemaleScaleMultiplier - Vector3.one).sqrMagnitude < 0.000001f;
            return maleId && femId;
        }
    }

    /// <summary>
    /// Complete universal attachment configuration for a single weapon (Vanilla, DLC, or Mod).
    /// </summary>
    [Serializable]
    public sealed class UniversalWeaponSpec
    {
        public string WeaponId;
        public string SourceTag;
        public string SharedGeometryOf;
        public bool OverrideAttachments;
        public int Attachments;
        public bool OverrideWeaponModFits;
        public int WeaponModFits;
        public bool Calibrated;
        public List<UniversalSocketSpec> Sockets = new List<UniversalSocketSpec>();
        public List<UniversalSlotFilterRule> SlotRules = new List<UniversalSlotFilterRule>();
        public List<UniversalPerModOffset> PerModOffsets = new List<UniversalPerModOffset>();
    }

    [Serializable]
    public sealed class UniversalWeaponModConfigFile
    {
        public int SchemaVersion = 1;
        public string PackName = "UniversalWeaponModConfig";
        public List<UniversalWeaponSpec> Weapons = new List<UniversalWeaponSpec>();
    }

    /// <summary>
    /// Runtime registry holding merged weapon mod configurations loaded from JSON files.
    /// </summary>
    public static class UniversalWeaponModRegistry
    {
        public const string DefaultConfigFileName = "weapon_mods_config.json";
        public const string PresetsFolderName = "presets";
        public const string GlobalPresetsFolderName = "weapon_mods_presets";

        private static readonly Dictionary<string, UniversalWeaponSpec> _specsById =
            new Dictionary<string, UniversalWeaponSpec>(StringComparer.OrdinalIgnoreCase);

        private static readonly List<string> _loadedFiles = new List<string>();
        private static int _totalSlotRulesCount;
        private static int _totalPerModOffsetsCount;

        public static int WeaponCount { get { return _specsById.Count; } }
        public static int LoadedFileCount { get { return _loadedFiles.Count; } }
        public static int SlotRuleCount { get { return _totalSlotRulesCount; } }
        public static int PerModOffsetCount { get { return _totalPerModOffsetsCount; } }

        public static void Clear()
        {
            _specsById.Clear();
            _loadedFiles.Clear();
            _totalSlotRulesCount = 0;
            _totalPerModOffsetsCount = 0;
        }

        public static void LoadAllFromDirectory(string modDirectory)
        {
            Clear();

            List<string> candidateFiles = new List<string>();

            if (!string.IsNullOrEmpty(modDirectory))
            {
                string mainConfig = Path.Combine(modDirectory, DefaultConfigFileName);
                if (File.Exists(mainConfig))
                {
                    candidateFiles.Add(mainConfig);
                }

                string localPresetsDir = Path.Combine(modDirectory, PresetsFolderName);
                CollectJsonFiles(localPresetsDir, candidateFiles);
            }

            // Also support a shared <AtomPersistentData>/Mods/weapon_mods_presets folder
            // (e.g. C:\Users\<user>\AppData\LocalLow\AtomTeam\Atom\Mods\weapon_mods_presets)
            // so third-party preset packs can drop JSON files without touching this mod's folder.
            try
            {
                string baseDataPath = (FileSystemWrapper.Instance != null && !string.IsNullOrEmpty(FileSystemWrapper.Instance.dataPath))
                    ? FileSystemWrapper.Instance.dataPath
                    : Application.persistentDataPath;
                if (!string.IsNullOrEmpty(baseDataPath))
                {
                    string modsDir = Path.Combine(baseDataPath, "Mods");
                    string globalPresetsDir = Path.Combine(modsDir, GlobalPresetsFolderName);
                    CollectJsonFiles(globalPresetsDir, candidateFiles);
                }
            }
            catch (Exception)
            {
                // Ignore if persistentDataPath is unavailable in non-standard contexts.
            }

            HashSet<string> seenPaths = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
            for (int i = 0; i < candidateFiles.Count; i++)
            {
                string fullPath;
                try
                {
                    fullPath = Path.GetFullPath(candidateFiles[i]);
                }
                catch (Exception)
                {
                    fullPath = candidateFiles[i];
                }

                if (!seenPaths.Add(fullPath))
                {
                    continue;
                }

                LoadConfigFile(fullPath);
            }

            RecountStats();
            Debug.Log("[UniversalWeaponModFramework] Loaded " + _loadedFiles.Count + " config file(s): " +
                      _specsById.Count + " weapon(s), " + _totalSlotRulesCount + " individual slot filter rule(s), " +
                      _totalPerModOffsetsCount + " per-mod offset(s).");
        }

        private static void CollectJsonFiles(string folder, List<string> target)
        {
            if (string.IsNullOrEmpty(folder) || !Directory.Exists(folder))
            {
                return;
            }

            try
            {
                string[] files = Directory.GetFiles(folder, "*.json", SearchOption.TopDirectoryOnly);
                Array.Sort(files, StringComparer.OrdinalIgnoreCase);
                for (int i = 0; i < files.Length; i++)
                {
                    target.Add(files[i]);
                }
            }
            catch (Exception ex)
            {
                Debug.LogWarning("[UniversalWeaponModFramework] Failed scanning presets folder '" + folder + "': " + ex.Message);
            }
        }

        public static bool LoadConfigFile(string filePath)
        {
            if (string.IsNullOrEmpty(filePath) || !File.Exists(filePath))
            {
                return false;
            }

            try
            {
                string json = File.ReadAllText(filePath, Encoding.UTF8);
                if (string.IsNullOrEmpty(json))
                {
                    return false;
                }

                UniversalWeaponModConfigFile file = JsonUtility.FromJson<UniversalWeaponModConfigFile>(json);
                if (file == null || file.Weapons == null)
                {
                    Debug.LogWarning("[UniversalWeaponModFramework] Config file had no Weapons list: " + filePath);
                    return false;
                }

                int applied = 0;
                for (int i = 0; i < file.Weapons.Count; i++)
                {
                    UniversalWeaponSpec spec = file.Weapons[i];
                    if (spec == null || string.IsNullOrEmpty(spec.WeaponId))
                    {
                        continue;
                    }

                    NormalizeSpec(spec);
                    _specsById[spec.WeaponId] = spec;
                    applied++;
                }

                _loadedFiles.Add(filePath);
                Debug.Log("[UniversalWeaponModFramework] Loaded '" + Path.GetFileName(filePath) + "' (" + applied + " weapon entries).");
                return true;
            }
            catch (Exception ex)
            {
                Debug.LogError("[UniversalWeaponModFramework] Failed to parse config '" + filePath + "': " + ex);
                return false;
            }
        }

        public static void RegisterSpec(UniversalWeaponSpec spec)
        {
            if (spec == null || string.IsNullOrEmpty(spec.WeaponId)) return;
            NormalizeSpec(spec);
            _specsById[spec.WeaponId] = spec;
            RecountStats();
        }

        private static void NormalizeSpec(UniversalWeaponSpec spec)
        {
            spec.WeaponId = spec.WeaponId.Trim().ToLowerInvariant();
            if (spec.Sockets == null) spec.Sockets = new List<UniversalSocketSpec>();
            if (spec.SlotRules == null) spec.SlotRules = new List<UniversalSlotFilterRule>();
            if (spec.PerModOffsets == null) spec.PerModOffsets = new List<UniversalPerModOffset>();

            for (int i = 0; i < spec.Sockets.Count; i++)
            {
                UniversalSocketSpec s = spec.Sockets[i];
                if (s.LocalScale.sqrMagnitude < 0.000001f) s.LocalScale = Vector3.one;
                if (s.FemaleLocalScale.sqrMagnitude < 0.000001f) s.FemaleLocalScale = Vector3.one;
                if (s.HiddenMeshNames == null) s.HiddenMeshNames = new List<string>();
                spec.Sockets[i] = s;
            }

            for (int i = 0; i < spec.PerModOffsets.Count; i++)
            {
                UniversalPerModOffset o = spec.PerModOffsets[i];
                if (o == null) continue;
                if (o.ScaleMultiplier.sqrMagnitude < 0.000001f) o.ScaleMultiplier = Vector3.one;
                if (o.FemaleScaleMultiplier.sqrMagnitude < 0.000001f) o.FemaleScaleMultiplier = Vector3.one;
            }
        }

        private static void RecountStats()
        {
            _totalSlotRulesCount = 0;
            _totalPerModOffsetsCount = 0;
            foreach (KeyValuePair<string, UniversalWeaponSpec> kv in _specsById)
            {
                UniversalWeaponSpec spec = kv.Value;
                if (spec == null) continue;
                if (spec.SlotRules != null)
                {
                    for (int i = 0; i < spec.SlotRules.Count; i++)
                    {
                        if (spec.SlotRules[i] != null && spec.SlotRules[i].HasAnyRule())
                        {
                            _totalSlotRulesCount++;
                        }
                    }
                }
                if (spec.PerModOffsets != null)
                {
                    for (int i = 0; i < spec.PerModOffsets.Count; i++)
                    {
                        if (spec.PerModOffsets[i] != null && !spec.PerModOffsets[i].IsIdentity())
                        {
                            _totalPerModOffsetsCount++;
                        }
                    }
                }
            }
        }

        public static bool TryGetSpec(string weaponId, out UniversalWeaponSpec spec)
        {
            if (string.IsNullOrEmpty(weaponId))
            {
                spec = null;
                return false;
            }
            return _specsById.TryGetValue(weaponId.Trim(), out spec);
        }

        public static bool TryGetSocket(UniversalWeaponSpec spec, WeaponModType modType, out UniversalSocketSpec socket)
        {
            if (spec != null && spec.Sockets != null)
            {
                for (int i = 0; i < spec.Sockets.Count; i++)
                {
                    if (spec.Sockets[i].ModType == modType)
                    {
                        socket = spec.Sockets[i];
                        return true;
                    }
                }
            }

            if (spec != null && !string.IsNullOrEmpty(spec.SharedGeometryOf))
            {
                UniversalWeaponSpec parent;
                if (TryGetSpec(spec.SharedGeometryOf, out parent) && parent != null && parent.Sockets != null)
                {
                    for (int i = 0; i < parent.Sockets.Count; i++)
                    {
                        if (parent.Sockets[i].ModType == modType)
                        {
                            socket = parent.Sockets[i];
                            return true;
                        }
                    }
                }
            }

            socket = default(UniversalSocketSpec);
            return false;
        }

        public static bool TryGetSlotRule(UniversalWeaponSpec spec, WeaponModType modType, out UniversalSlotFilterRule rule)
        {
            if (spec != null && spec.SlotRules != null)
            {
                for (int i = 0; i < spec.SlotRules.Count; i++)
                {
                    UniversalSlotFilterRule r = spec.SlotRules[i];
                    if (r != null && r.ModType == modType && r.HasAnyRule())
                    {
                        rule = r;
                        return true;
                    }
                }
            }

            rule = null;
            return false;
        }

        public static bool TryGetPerModOffset(
            UniversalWeaponSpec spec,
            WeaponModType modType,
            string modId,
            out UniversalPerModOffset offset)
        {
            if (spec != null && !string.IsNullOrEmpty(modId) && spec.PerModOffsets != null)
            {
                for (int i = 0; i < spec.PerModOffsets.Count; i++)
                {
                    UniversalPerModOffset o = spec.PerModOffsets[i];
                    if (o != null && o.ModType == modType &&
                        string.Equals(o.ModId, modId, StringComparison.OrdinalIgnoreCase) &&
                        !o.IsIdentity())
                    {
                        offset = o;
                        return true;
                    }
                }
            }

            if (spec != null && !string.IsNullOrEmpty(spec.SharedGeometryOf))
            {
                UniversalWeaponSpec parent;
                if (TryGetSpec(spec.SharedGeometryOf, out parent) && parent != null && parent != spec)
                {
                    return TryGetPerModOffset(parent, modType, modId, out offset);
                }
            }

            offset = null;
            return false;
        }

        /// <summary>
        /// Evaluates individual per-weapon / per-slot attachment rules.
        /// Returns true if a rule explicitly decided compatibility (result stored in 'allowed'),
        /// or false to let vanilla WeaponModProto.HasWeaponFit run normally.
        /// </summary>
        public static bool TryEvaluateModCompatibility(WeaponProto weapon, WeaponModProto mod, out bool allowed)
        {
            allowed = false;
            if (weapon == null || mod == null)
            {
                return false;
            }

            UniversalWeaponSpec spec;
            if (!TryGetSpec(weapon.name, out spec) || spec == null)
            {
                return false;
            }

            UniversalSlotFilterRule rule;
            if (!TryGetSlotRule(spec, mod.ModType, out rule) || rule == null)
            {
                return false;
            }

            string modId = mod.name;
            if (string.IsNullOrEmpty(modId))
            {
                return false;
            }

            // Explicit deny always wins.
            if (rule.ContainsDenied(modId))
            {
                allowed = false;
                return true;
            }

            // Explicit allow enables the mod even across different WeaponFit groups.
            if (rule.ContainsAllowed(modId))
            {
                allowed = true;
                return true;
            }

            // Strict whitelist mode blocks everything not explicitly in AllowedMods.
            if (rule.UseWhitelistOnly)
            {
                allowed = false;
                return true;
            }

            // Otherwise defer to standard WeaponFit / FitList logic.
            return false;
        }
    }
}
