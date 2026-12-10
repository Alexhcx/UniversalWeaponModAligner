using System;
using System.Collections.Generic;
using System.Runtime.CompilerServices;
using UnityEngine;

namespace UniversalWeaponModFramework
{
    /// <summary>
    /// Shared runtime + editor patcher for applying UniversalWeaponSpec configurations
    /// onto any WeaponProto and any WeaponLink instance (Vanilla, DLC, or Mod).
    /// </summary>
    public static class UniversalWeaponModPatcher
    {
        private static readonly object PatchedMarker = new object();
        private static ConditionalWeakTable<WeaponProto, object> _patchedProtos = new ConditionalWeakTable<WeaponProto, object>();
        private static ConditionalWeakTable<WeaponLink, object> _patchedLinks = new ConditionalWeakTable<WeaponLink, object>();

        public static readonly WeaponModType[] AllModTypesOrdered =
        {
            WeaponModType.Muzzle,
            WeaponModType.Barrel,
            WeaponModType.Underbarrel,
            WeaponModType.Scope,
            WeaponModType.Grip,
            WeaponModType.Stock,
            WeaponModType.Magazine
        };

        public static void ResetPatchedCaches()
        {
            _patchedProtos = new ConditionalWeakTable<WeaponProto, object>();
            _patchedLinks = new ConditionalWeakTable<WeaponLink, object>();
        }

        /// <summary>
        /// Ensures a WeaponProto has its configured Attachments and WeaponModFits applied.
        /// Safe to call repeatedly; O(1) lookup via ConditionalWeakTable.
        /// </summary>
        public static void EnsureWeaponProtoPatched(WeaponProto proto)
        {
            if (proto == null) return;
            object marker;
            if (_patchedProtos.TryGetValue(proto, out marker))
            {
                return;
            }
            _patchedProtos.Add(proto, PatchedMarker);

            UniversalWeaponSpec spec;
            if (!UniversalWeaponModRegistry.TryGetSpec(proto.name, out spec) || spec == null)
            {
                return;
            }

            if (spec.OverrideAttachments)
            {
                proto.Attachments = (WeaponProto.AttachmentType)spec.Attachments;
            }

            if (spec.OverrideWeaponModFits)
            {
                proto.WeaponModFits = (WeaponModProto.WeaponFit)spec.WeaponModFits;
            }
        }

        /// <summary>
        /// Merges configured 3D attachment sockets (and hidden meshes) onto a live WeaponLink instance.
        /// Preserves existing vanilla/mod sockets for any slot not explicitly overridden.
        /// </summary>
        public static void EnsureWeaponLinkPatched(WeaponLink wl, WeaponProto proto)
        {
            if (wl == null || proto == null) return;
            object marker;
            if (_patchedLinks.TryGetValue(wl, out marker))
            {
                return;
            }
            _patchedLinks.Add(wl, PatchedMarker);

            UniversalWeaponSpec spec;
            if (!UniversalWeaponModRegistry.TryGetSpec(proto.name, out spec) || spec == null)
            {
                return;
            }

            // Collect existing sockets by WeaponModType so untouched vanilla/mod sockets survive intact.
            Dictionary<WeaponModType, WeaponLink.Attachment> byType = new Dictionary<WeaponModType, WeaponLink.Attachment>();
            if (wl.attachments != null)
            {
                for (int i = 0; i < wl.attachments.Length; i++)
                {
                    byType[wl.attachments[i].weaponModType] = wl.attachments[i];
                }
            }

            Transform root = wl.transform;
            Transform maleChild;
            Transform femaleChild;
            FindGenderChildren(root, out maleChild, out femaleChild);
            bool hasDistinctFemale = HasDistinctGenderDelta(maleChild, femaleChild);

            bool changed = false;

            for (int i = 0; i < AllModTypesOrdered.Length; i++)
            {
                WeaponModType modType = AllModTypesOrdered[i];
                UniversalSocketSpec socketSpec;
                bool hasConfiguredSocket = UniversalWeaponModRegistry.TryGetSocket(spec, modType, out socketSpec);

                if (!hasConfiguredSocket)
                {
                    // If the user enabled a new slot via OverrideAttachments without a saved socket
                    // and the prefab didn't already have one, synthesize a safe auto-estimated socket.
                    if (proto.SupportsAttachment(modType) && !byType.ContainsKey(modType))
                    {
                        socketSpec = EstimateDefaultSocket(wl.gameObject, wl, proto.WeaponModFits, modType);
                        hasConfiguredSocket = true;
                    }
                    else
                    {
                        continue;
                    }
                }

                // Remove any previous UWM slot transforms if re-patching.
                DestroyExistingChild(root, "UWM_" + modType + "Slot");
                DestroyExistingChild(root, "UWM_" + modType + "Slot_Female");

                GameObject mainSlot = CreateSlotObject(
                    root,
                    "UWM_" + modType + "Slot",
                    socketSpec.LocalPosition,
                    socketSpec.LocalEulerAngles,
                    socketSpec.LocalScale);

                GameObject femaleSlot = null;
                if (socketSpec.HasFemaleOverride)
                {
                    femaleSlot = CreateSlotObject(
                        root,
                        "UWM_" + modType + "Slot_Female",
                        socketSpec.FemaleLocalPosition,
                        socketSpec.FemaleLocalEulerAngles,
                        socketSpec.FemaleLocalScale);
                }
                else if (hasDistinctFemale)
                {
                    Vector3 fPos;
                    Vector3 fEuler;
                    Vector3 fScale;
                    ComputeFemaleSocketFromGenderDelta(
                        root,
                        maleChild,
                        femaleChild,
                        socketSpec.LocalPosition,
                        socketSpec.LocalEulerAngles,
                        socketSpec.LocalScale,
                        out fPos,
                        out fEuler,
                        out fScale);

                    femaleSlot = CreateSlotObject(
                        root,
                        "UWM_" + modType + "Slot_Female",
                        fPos,
                        fEuler,
                        fScale);
                }

                GameObject[] hiddenObjs = ResolveHiddenObjects(root, socketSpec.HiddenMeshNames, byType, modType);

                WeaponLink.Attachment entry = new WeaponLink.Attachment();
                entry.weaponModType = modType;
                entry.link = mainSlot;
                entry.maleLink = femaleSlot != null ? mainSlot : null;
                entry.femaleLink = femaleSlot;
                entry.hidden = hiddenObjs;

                byType[modType] = entry;
                changed = true;
            }

            if (changed)
            {
                List<WeaponLink.Attachment> merged = new List<WeaponLink.Attachment>(byType.Count);
                for (int i = 0; i < AllModTypesOrdered.Length; i++)
                {
                    WeaponLink.Attachment a;
                    if (byType.TryGetValue(AllModTypesOrdered[i], out a))
                    {
                        merged.Add(a);
                    }
                }
                wl.attachments = merged.ToArray();
            }
        }

        /// <summary>
        /// Snapshots current child counts on each WeaponLink slot target before ShowAttachments runs.
        /// </summary>
        public static Dictionary<Transform, int> SnapshotSlotChildCounts(WeaponLink wl)
        {
            if (wl == null || wl.attachments == null || wl.attachments.Length == 0)
            {
                return null;
            }

            Dictionary<Transform, int> counts = new Dictionary<Transform, int>();
            for (int i = 0; i < wl.attachments.Length; i++)
            {
                WeaponLink.Attachment a = wl.attachments[i];
                RecordChildCount(counts, a.link);
                RecordChildCount(counts, a.maleLink);
                RecordChildCount(counts, a.femaleLink);
            }
            return counts;
        }

        private static void RecordChildCount(Dictionary<Transform, int> counts, GameObject go)
        {
            if (go == null) return;
            Transform t = go.transform;
            if (!counts.ContainsKey(t))
            {
                counts[t] = t.childCount;
            }
        }

        /// <summary>
        /// Applies optional per-attachment transform offsets to visuals just spawned by ShowAttachments.
        /// </summary>
        public static void ApplyPerModOffsets(
            WeaponLink wl,
            Weapon weapon,
            bool useGenderLink,
            CreatureProto.GenderType gender,
            Dictionary<Transform, int> preCounts)
        {
            if (wl == null || weapon == null || wl.attachments == null || preCounts == null)
            {
                return;
            }

            WeaponProto proto = weapon.BasePrototype;
            if (proto == null) return;

            UniversalWeaponSpec spec;
            if (!UniversalWeaponModRegistry.TryGetSpec(proto.name, out spec) || spec == null)
            {
                return;
            }

            bool isFemale = useGenderLink && gender == CreatureProto.GenderType.Female;

            for (int i = 0; i < wl.attachments.Length; i++)
            {
                WeaponLink.Attachment attachment = wl.attachments[i];
                WeaponModProto installProto = weapon.GetInstallProto(attachment.weaponModType);
                if (installProto == null) continue;

                UniversalPerModOffset offset;
                if (!UniversalWeaponModRegistry.TryGetPerModOffset(spec, attachment.weaponModType, installProto.name, out offset) || offset == null)
                {
                    continue;
                }

                GameObject target = attachment.link;
                if (useGenderLink)
                {
                    GameObject genderTarget = isFemale ? attachment.femaleLink : attachment.maleLink;
                    if (genderTarget != null)
                    {
                        target = genderTarget;
                    }
                }
                if (target == null) continue;

                Transform slotTr = target.transform;
                int beforeCount;
                if (!preCounts.TryGetValue(slotTr, out beforeCount))
                {
                    beforeCount = 0;
                }

                if (slotTr.childCount <= beforeCount)
                {
                    continue;
                }

                // Collect newly instantiated visuals under this slot.
                List<Transform> newlySpawned = new List<Transform>();
                for (int c = beforeCount; c < slotTr.childCount; c++)
                {
                    newlySpawned.Add(slotTr.GetChild(c));
                }

                Vector3 posOff = (isFemale && offset.HasFemaleOverride) ? offset.FemalePositionOffset : offset.PositionOffset;
                Vector3 eulerOff = (isFemale && offset.HasFemaleOverride) ? offset.FemaleEulerOffset : offset.EulerOffset;
                Vector3 scaleMul = (isFemale && offset.HasFemaleOverride) ? offset.FemaleScaleMultiplier : offset.ScaleMultiplier;
                if (scaleMul.sqrMagnitude < 0.000001f) scaleMul = Vector3.one;

                GameObject offsetHolder = new GameObject("UWM_Offset_" + installProto.name);
                offsetHolder.transform.SetParent(slotTr, false);
                offsetHolder.transform.localPosition = posOff;
                offsetHolder.transform.localEulerAngles = eulerOff;
                offsetHolder.transform.localScale = scaleMul;

                for (int c = 0; c < newlySpawned.Count; c++)
                {
                    newlySpawned[c].SetParent(offsetHolder.transform, false);
                }
            }
        }

        private static GameObject[] ResolveHiddenObjects(
            Transform root,
            List<string> hiddenNames,
            Dictionary<WeaponModType, WeaponLink.Attachment> existingByType,
            WeaponModType modType)
        {
            if (hiddenNames == null || hiddenNames.Count == 0)
            {
                WeaponLink.Attachment existing;
                if (existingByType.TryGetValue(modType, out existing) && existing.hidden != null)
                {
                    return existing.hidden;
                }
                return new GameObject[0];
            }

            List<GameObject> found = new List<GameObject>();
            HashSet<GameObject> seen = new HashSet<GameObject>();
            Transform[] allChildren = root.GetComponentsInChildren<Transform>(true);

            for (int i = 0; i < hiddenNames.Count; i++)
            {
                string key = hiddenNames[i];
                if (string.IsNullOrEmpty(key)) continue;

                // First try exact relative path from root.
                Transform byPath = root.Find(key);
                if (byPath != null && seen.Add(byPath.gameObject))
                {
                    found.Add(byPath.gameObject);
                    continue;
                }

                // Fallback: match by child GameObject name (case-insensitive).
                for (int j = 0; j < allChildren.Length; j++)
                {
                    Transform t = allChildren[j];
                    if (t == null || t == root) continue;
                    if (string.Equals(t.name, key, StringComparison.OrdinalIgnoreCase) && seen.Add(t.gameObject))
                    {
                        found.Add(t.gameObject);
                    }
                }
            }

            return found.ToArray();
        }

        private static void DestroyExistingChild(Transform root, string childName)
        {
            if (root == null) return;
            Transform existing = root.Find(childName);
            if (existing != null)
            {
                UnityEngine.Object.Destroy(existing.gameObject);
            }
        }

        public static string GetRelativeTransformPath(Transform root, Transform child)
        {
            if (root == null || child == null || child == root) return string.Empty;
            List<string> parts = new List<string>();
            Transform cur = child;
            while (cur != null && cur != root)
            {
                parts.Add(cur.name);
                cur = cur.parent;
            }
            parts.Reverse();
            return string.Join("/", parts.ToArray());
        }

        public static void FindGenderChildren(Transform root, out Transform maleChild, out Transform femaleChild)
        {
            maleChild = null;
            femaleChild = null;
            if (root == null) return;

            GenderLink[] links = root.GetComponentsInChildren<GenderLink>(true);
            for (int i = 0; i < links.Length; i++)
            {
                if (links[i] == null) continue;
                if (links[i].gender == CreatureProto.GenderType.Male && maleChild == null)
                {
                    maleChild = links[i].transform;
                }
                else if (links[i].gender == CreatureProto.GenderType.Female && femaleChild == null)
                {
                    femaleChild = links[i].transform;
                }
            }
        }

        public static bool HasDistinctGenderDelta(Transform maleChild, Transform femaleChild)
        {
            if (maleChild == null || femaleChild == null)
            {
                return false;
            }

            return (maleChild.localPosition - femaleChild.localPosition).sqrMagnitude > 0.00001f ||
                   Quaternion.Angle(maleChild.localRotation, femaleChild.localRotation) > 0.05f ||
                   (maleChild.localScale - femaleChild.localScale).sqrMagnitude > 0.00001f;
        }

        public static void ComputeFemaleSocketFromGenderDelta(
            Transform root,
            Transform maleChild,
            Transform femaleChild,
            Vector3 malePosInRoot,
            Vector3 maleEulerInRoot,
            Vector3 maleScaleInRoot,
            out Vector3 femalePosInRoot,
            out Vector3 femaleEulerInRoot,
            out Vector3 femaleScaleInRoot)
        {
            if (root == null || maleChild == null || femaleChild == null)
            {
                femalePosInRoot = malePosInRoot;
                femaleEulerInRoot = maleEulerInRoot;
                femaleScaleInRoot = maleScaleInRoot;
                return;
            }

            Matrix4x4 rootToMale = maleChild.worldToLocalMatrix * root.localToWorldMatrix;
            Matrix4x4 femaleToRoot = root.worldToLocalMatrix * femaleChild.localToWorldMatrix;

            Vector3 ptInMale = rootToMale.MultiplyPoint3x4(malePosInRoot);
            femalePosInRoot = femaleToRoot.MultiplyPoint3x4(ptInMale);

            Quaternion maleRotInRoot = Quaternion.Inverse(root.rotation) * maleChild.rotation;
            Quaternion femaleRotInRoot = Quaternion.Inverse(root.rotation) * femaleChild.rotation;
            Quaternion rotDelta = femaleRotInRoot * Quaternion.Inverse(maleRotInRoot);
            femaleEulerInRoot = (rotDelta * Quaternion.Euler(maleEulerInRoot)).eulerAngles;

            float ratioX = Mathf.Abs(maleChild.localScale.x) > 0.0001f ? femaleChild.localScale.x / maleChild.localScale.x : 1f;
            float ratioY = Mathf.Abs(maleChild.localScale.y) > 0.0001f ? femaleChild.localScale.y / maleChild.localScale.y : 1f;
            float ratioZ = Mathf.Abs(maleChild.localScale.z) > 0.0001f ? femaleChild.localScale.z / maleChild.localScale.z : 1f;
            float uniformRatio = (Mathf.Abs(ratioX) + Mathf.Abs(ratioY) + Mathf.Abs(ratioZ)) / 3f;
            femaleScaleInRoot = maleScaleInRoot * uniformRatio;
        }

        public static UniversalSocketSpec EstimateDefaultSocket(
            GameObject weaponRoot,
            WeaponLink wl,
            WeaponModProto.WeaponFit fits,
            WeaponModType modType)
        {
            Bounds b = ComputeMaleBoundsInRootSpace(weaponRoot);
            bool hasFlash = wl != null && wl.FlashSlot != null;
            Vector3 flashPos = hasFlash
                ? weaponRoot.transform.InverseTransformPoint(wl.FlashSlot.transform.position)
                : new Vector3(b.max.x, b.center.y + b.size.y * 0.25f, b.center.z);

            bool isPistol = (fits & WeaponModProto.WeaponFit.Pistol) != 0;
            bool isCrossbow = (fits & WeaponModProto.WeaponFit.Crossbow) != 0;

            switch (modType)
            {
                case WeaponModType.Muzzle:
                {
                    float backOffset = isPistol ? 0.06f : 0.11f;
                    Vector3 pos = new Vector3(flashPos.x - backOffset, flashPos.y, flashPos.z);
                    return UniversalSocketSpec.Create(modType, pos, new Vector3(0f, 90f, 270f), Vector3.one);
                }
                case WeaponModType.Scope:
                {
                    float x = isPistol ? Mathf.Lerp(0.10f, flashPos.x, 0.35f) : (isCrossbow ? 0.15f : 0.20f);
                    float y = isPistol ? flashPos.y + 0.03f : Mathf.Max(flashPos.y + 0.08f, b.max.y - 0.05f);
                    Vector3 pos = new Vector3(x, y, flashPos.z);
                    return UniversalSocketSpec.Create(modType, pos, new Vector3(0f, 90f, 0f), Vector3.one);
                }
                case WeaponModType.Underbarrel:
                {
                    float x = isPistol ? flashPos.x * 0.55f : Mathf.Max(0.45f, flashPos.x - 0.42f);
                    float y = isPistol ? flashPos.y - 0.05f : flashPos.y - 0.03f;
                    Vector3 pos = new Vector3(x, y, flashPos.z);
                    return UniversalSocketSpec.Create(modType, pos, new Vector3(0f, 90f, 0f), Vector3.one);
                }
                case WeaponModType.Grip:
                {
                    Vector3 pos = isPistol
                        ? new Vector3(-0.06f, -0.19f, flashPos.z)
                        : new Vector3(-0.10f, -0.21f, flashPos.z);
                    return UniversalSocketSpec.Create(modType, pos, new Vector3(16f, 90f, 0f), Vector3.one);
                }
                case WeaponModType.Stock:
                {
                    float x = Mathf.Min(-0.55f, b.min.x + 0.25f);
                    float y = b.center.y + b.size.y * 0.10f;
                    Vector3 pos = new Vector3(x, y, flashPos.z);
                    return UniversalSocketSpec.Create(modType, pos, new Vector3(0f, 90f, 0f), Vector3.one);
                }
                case WeaponModType.Magazine:
                {
                    if ((fits & WeaponModProto.WeaponFit.Shotgun) != 0)
                    {
                        Vector3 pos = new Vector3(-0.55f, -0.12f, flashPos.z - 0.04f);
                        return UniversalSocketSpec.Create(modType, pos, new Vector3(0f, 270f, 0f), Vector3.one);
                    }
                    Vector3 magPos = new Vector3(0.34f, -0.05f, flashPos.z);
                    return UniversalSocketSpec.Create(modType, magPos, new Vector3(0f, 90f, 0f), Vector3.one);
                }
                case WeaponModType.Barrel:
                {
                    Vector3 barrelPos = new Vector3(b.center.x, b.center.y, b.center.z);
                    return UniversalSocketSpec.Create(modType, barrelPos, new Vector3(0f, 90f, 0f), Vector3.one);
                }
                default:
                    return UniversalSocketSpec.Create(modType, new Vector3(0.25f, 0.05f, 0f), new Vector3(0f, 90f, 0f), Vector3.one);
            }
        }

        public static Bounds ComputeMaleBoundsInRootSpace(GameObject root)
        {
            if (root == null)
            {
                return new Bounds(Vector3.zero, Vector3.one);
            }

            Transform maleChild;
            Transform femaleChild;
            FindGenderChildren(root.transform, out maleChild, out femaleChild);
            Transform searchRoot = maleChild != null ? maleChild : root.transform;

            bool hasAny = false;
            Bounds total = new Bounds();
            Matrix4x4 rootWorldToLocal = root.transform.worldToLocalMatrix;

            MeshFilter[] filters = searchRoot.GetComponentsInChildren<MeshFilter>(true);
            for (int i = 0; i < filters.Length; i++)
            {
                if (filters[i] == null || filters[i].sharedMesh == null) continue;
                if (femaleChild != null && maleChild == null && filters[i].transform.IsChildOf(femaleChild)) continue;

                Bounds mb = filters[i].sharedMesh.bounds;
                Matrix4x4 m = rootWorldToLocal * filters[i].transform.localToWorldMatrix;
                EncapsulateTransformedBounds(ref total, ref hasAny, mb, m);
            }

            SkinnedMeshRenderer[] skinned = searchRoot.GetComponentsInChildren<SkinnedMeshRenderer>(true);
            for (int i = 0; i < skinned.Length; i++)
            {
                if (skinned[i] == null || skinned[i].sharedMesh == null) continue;
                if (femaleChild != null && maleChild == null && skinned[i].transform.IsChildOf(femaleChild)) continue;

                Bounds mb = skinned[i].sharedMesh.bounds;
                Matrix4x4 m = rootWorldToLocal * skinned[i].transform.localToWorldMatrix;
                EncapsulateTransformedBounds(ref total, ref hasAny, mb, m);
            }

            return hasAny ? total : new Bounds(new Vector3(0.4f, 0f, 0f), new Vector3(1.5f, 0.4f, 0.15f));
        }

        private static void EncapsulateTransformedBounds(ref Bounds total, ref bool hasAny, Bounds localBounds, Matrix4x4 matrix)
        {
            Vector3 min = localBounds.min;
            Vector3 max = localBounds.max;

            for (int ix = 0; ix < 2; ix++)
            {
                for (int iy = 0; iy < 2; iy++)
                {
                    for (int iz = 0; iz < 2; iz++)
                    {
                        Vector3 corner = new Vector3(
                            ix == 0 ? min.x : max.x,
                            iy == 0 ? min.y : max.y,
                            iz == 0 ? min.z : max.z);

                        Vector3 transformed = matrix.MultiplyPoint3x4(corner);
                        if (!hasAny)
                        {
                            total = new Bounds(transformed, Vector3.zero);
                            hasAny = true;
                        }
                        else
                        {
                            total.Encapsulate(transformed);
                        }
                    }
                }
            }
        }

        private static GameObject CreateSlotObject(Transform parent, string name, Vector3 localPos, Vector3 localEuler, Vector3 localScale)
        {
            GameObject slot = new GameObject(name);
            slot.transform.SetParent(parent, false);
            slot.transform.localPosition = localPos;
            slot.transform.localEulerAngles = localEuler;
            slot.transform.localScale = localScale;
            return slot;
        }
    }
}
