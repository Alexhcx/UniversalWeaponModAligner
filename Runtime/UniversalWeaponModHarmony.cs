using System;
using System.Collections.Generic;
using System.Reflection;
using HarmonyLib;
using UnityEngine;

namespace UniversalWeaponModFramework
{
    /// <summary>
    /// Installs Harmony runtime hooks for:
    /// 1. Lazy per-instance WeaponProto patching (Attachments & WeaponModFits) across Vanilla, DLC, and any Mod.
    /// 2. Individual per-weapon / per-slot attachment filtering (blacklist, cross-group allow, strict whitelist)
    ///    via WeaponModProto.HasWeaponFit(WeaponProto).
    /// 3. Universal 3D socket merging (Male/Female + hidden meshes) and per-attachment micro-offsets
    ///    via WeaponLink.ShowAttachments(Weapon, bool, GenderType).
    /// </summary>
    public static class UniversalWeaponModHarmony
    {
        public const string HarmonyId = "com.atomrpg.universalweaponmodframework";

        private static Harmony _harmony;
        private static bool _installed;

        public static bool IsInstalled { get { return _installed; } }

        public static void Install()
        {
            if (_installed)
            {
                return;
            }

            try
            {
                _harmony = new Harmony(HarmonyId);

                int patchedCount = 0;

                // 1. WeaponModProto.HasWeaponFit(WeaponProto) -> individual per-mod allow/deny rules.
                MethodInfo hasWeaponFit = typeof(WeaponModProto).GetMethod(
                    "HasWeaponFit",
                    BindingFlags.Public | BindingFlags.Instance,
                    null,
                    new Type[] { typeof(WeaponProto) },
                    null);
                if (hasWeaponFit != null)
                {
                    MethodInfo prefix = typeof(UniversalWeaponModHarmony).GetMethod(
                        "HasWeaponFit_Prefix",
                        BindingFlags.NonPublic | BindingFlags.Static);
                    _harmony.Patch(hasWeaponFit, new HarmonyMethod(prefix), null);
                    patchedCount++;
                }
                else
                {
                    Debug.LogError("[UniversalWeaponModFramework] Could not locate WeaponModProto.HasWeaponFit(WeaponProto).");
                }

                // 2. WeaponLink.ShowAttachments(Weapon, bool, GenderType) -> universal socket merge + per-mod offsets.
                MethodInfo showAttachments = typeof(WeaponLink).GetMethod(
                    "ShowAttachments",
                    BindingFlags.NonPublic | BindingFlags.Instance,
                    null,
                    new Type[] { typeof(Weapon), typeof(bool), typeof(CreatureProto.GenderType) },
                    null);
                if (showAttachments != null)
                {
                    MethodInfo prefix = typeof(UniversalWeaponModHarmony).GetMethod(
                        "ShowAttachments_Prefix",
                        BindingFlags.NonPublic | BindingFlags.Static);
                    MethodInfo postfix = typeof(UniversalWeaponModHarmony).GetMethod(
                        "ShowAttachments_Postfix",
                        BindingFlags.NonPublic | BindingFlags.Static);
                    _harmony.Patch(showAttachments, new HarmonyMethod(prefix), new HarmonyMethod(postfix));
                    patchedCount++;
                }
                else
                {
                    Debug.LogError("[UniversalWeaponModFramework] Could not locate WeaponLink.ShowAttachments(Weapon, bool, GenderType).");
                }

                // 3. Lazy WeaponProto patching hooks (covers Vanilla, DLC, Phenomenon, and any Workshop mod).
                MethodInfo protoPostfix = typeof(UniversalWeaponModHarmony).GetMethod(
                    "WeaponProtoResult_Postfix",
                    BindingFlags.NonPublic | BindingFlags.Static);
                MethodInfo protoPrefix = typeof(UniversalWeaponModHarmony).GetMethod(
                    "WeaponProtoInstance_Prefix",
                    BindingFlags.NonPublic | BindingFlags.Static);

                PropertyInfo baseProtoProp = typeof(Weapon).GetProperty("BasePrototype", BindingFlags.Public | BindingFlags.Instance);
                if (baseProtoProp != null && baseProtoProp.GetGetMethod(true) != null)
                {
                    _harmony.Patch(baseProtoProp.GetGetMethod(true), null, new HarmonyMethod(protoPostfix));
                    patchedCount++;
                }

                PropertyInfo protoProp = typeof(Weapon).GetProperty("Prototype", BindingFlags.Public | BindingFlags.Instance);
                if (protoProp != null && protoProp.GetGetMethod(true) != null)
                {
                    _harmony.Patch(protoProp.GetGetMethod(true), null, new HarmonyMethod(protoPostfix));
                    patchedCount++;
                }

                MethodInfo createEntity = typeof(WeaponProto).GetMethod("CreateEntity", BindingFlags.Public | BindingFlags.Instance);
                if (createEntity != null)
                {
                    _harmony.Patch(createEntity, new HarmonyMethod(protoPrefix), null);
                    patchedCount++;
                }

                MethodInfo supportsAttachment = typeof(WeaponProto).GetMethod("SupportsAttachment", BindingFlags.Public | BindingFlags.Instance);
                if (supportsAttachment != null)
                {
                    _harmony.Patch(supportsAttachment, new HarmonyMethod(protoPrefix), null);
                    patchedCount++;
                }

                _installed = true;
                Debug.Log("[UniversalWeaponModFramework] Harmony installed successfully (" + patchedCount + " hooks active).");
            }
            catch (Exception ex)
            {
                Debug.LogError("[UniversalWeaponModFramework] Failed to install Harmony patches: " + ex);
            }
        }

        public static void Uninstall()
        {
            if (!_installed || _harmony == null)
            {
                return;
            }

            try
            {
                _harmony.UnpatchAll(HarmonyId);
                _harmony = null;
                _installed = false;
                Debug.Log("[UniversalWeaponModFramework] Harmony patches uninstalled.");
            }
            catch (Exception ex)
            {
                Debug.LogWarning("[UniversalWeaponModFramework] Error while uninstalling Harmony patches: " + ex.Message);
            }
        }

        private static bool HasWeaponFit_Prefix(WeaponModProto __instance, WeaponProto weapon, ref bool __result)
        {
            if (weapon == null || __instance == null)
            {
                return true;
            }

            UniversalWeaponModPatcher.EnsureWeaponProtoPatched(weapon);

            bool decision;
            if (UniversalWeaponModRegistry.TryEvaluateModCompatibility(weapon, __instance, out decision))
            {
                __result = decision;
                return false;
            }

            return true;
        }

        private static void ShowAttachments_Prefix(
            WeaponLink __instance,
            Weapon weapon,
            out Dictionary<Transform, int> __state)
        {
            __state = null;
            if (__instance == null || weapon == null)
            {
                return;
            }

            WeaponProto proto = weapon.BasePrototype;
            if (proto != null)
            {
                UniversalWeaponModPatcher.EnsureWeaponProtoPatched(proto);
                UniversalWeaponModPatcher.EnsureWeaponLinkPatched(__instance, proto);
            }

            __state = UniversalWeaponModPatcher.SnapshotSlotChildCounts(__instance);
        }

        private static void ShowAttachments_Postfix(
            WeaponLink __instance,
            Weapon weapon,
            bool useGenderLink,
            CreatureProto.GenderType gender,
            Dictionary<Transform, int> __state)
        {
            if (__instance == null || weapon == null || __state == null)
            {
                return;
            }

            UniversalWeaponModPatcher.ApplyPerModOffsets(__instance, weapon, useGenderLink, gender, __state);
        }

        private static void WeaponProtoResult_Postfix(WeaponProto __result)
        {
            if (__result != null)
            {
                UniversalWeaponModPatcher.EnsureWeaponProtoPatched(__result);
            }
        }

        private static void WeaponProtoInstance_Prefix(WeaponProto __instance)
        {
            if (__instance != null)
            {
                UniversalWeaponModPatcher.EnsureWeaponProtoPatched(__instance);
            }
        }
    }
}
