using System;
using System.IO;
using System.Reflection;
using System.Runtime.CompilerServices;
using UnityEngine;

namespace UniversalWeaponModFramework
{
    /// <summary>
    /// Resolves 0Harmony.dll transparently from:
    /// 1. Already-loaded assemblies in the AppDomain (reuses Harmony if another mod loaded it first),
    /// 2. Sidecar 0Harmony.dll in the mod directory, or
    /// 3. Embedded managed resource inside UniversalWeaponModFramework.dll (single-DLL deployment!).
    /// </summary>
    internal static class EmbeddedHarmonyResolver
    {
        private const string EmbeddedResourceName = "UniversalWeaponModFramework.Embedded.0Harmony.dll";
        private static bool _registered;
        private static string _modDir;
        private static Assembly _selfAssembly;

        public static void Register(Assembly selfAssembly, string modDir)
        {
            _selfAssembly = selfAssembly;
            _modDir = modDir;
            if (_registered) return;
            _registered = true;
            AppDomain.CurrentDomain.AssemblyResolve += OnAssemblyResolve;
        }

        private static Assembly OnAssemblyResolve(object sender, ResolveEventArgs args)
        {
            if (args == null || string.IsNullOrEmpty(args.Name))
            {
                return null;
            }

            AssemblyName requested;
            try
            {
                requested = new AssemblyName(args.Name);
            }
            catch (Exception)
            {
                return null;
            }

            if (!string.Equals(requested.Name, "0Harmony", StringComparison.OrdinalIgnoreCase))
            {
                return null;
            }

            // 1. Check if 0Harmony is already loaded in this AppDomain.
            Assembly[] loaded = AppDomain.CurrentDomain.GetAssemblies();
            for (int i = 0; i < loaded.Length; i++)
            {
                try
                {
                    if (string.Equals(loaded[i].GetName().Name, "0Harmony", StringComparison.OrdinalIgnoreCase))
                    {
                        return loaded[i];
                    }
                }
                catch (Exception)
                {
                }
            }

            // 2. Check sidecar file next to this mod DLL.
            if (!string.IsNullOrEmpty(_modDir))
            {
                string sidecar = Path.Combine(_modDir, "0Harmony.dll");
                if (File.Exists(sidecar))
                {
                    try
                    {
                        Debug.Log("[UniversalWeaponModFramework] Loading sidecar 0Harmony.dll from: " + sidecar);
                        return Assembly.LoadFrom(sidecar);
                    }
                    catch (Exception ex)
                    {
                        Debug.LogWarning("[UniversalWeaponModFramework] Failed loading sidecar 0Harmony.dll: " + ex.Message);
                    }
                }
            }

            // 3. Load from embedded resource inside UniversalWeaponModFramework.dll.
            if (_selfAssembly != null)
            {
                try
                {
                    using (Stream stream = _selfAssembly.GetManifestResourceStream(EmbeddedResourceName))
                    {
                        if (stream != null)
                        {
                            byte[] raw = new byte[stream.Length];
                            int offset = 0;
                            while (offset < raw.Length)
                            {
                                int read = stream.Read(raw, offset, raw.Length - offset);
                                if (read <= 0) break;
                                offset += read;
                            }
                            Debug.Log("[UniversalWeaponModFramework] Loaded embedded 0Harmony.dll (" + raw.Length + " bytes).");
                            return Assembly.Load(raw);
                        }
                    }
                }
                catch (Exception ex)
                {
                    Debug.LogError("[UniversalWeaponModFramework] Failed loading embedded 0Harmony.dll: " + ex);
                }
            }

            return null;
        }
    }

    /// <summary>
    /// ATOM RPG entry point (reserved class name: ModEntryPoint).
    /// Deliberately avoids referencing HarmonyLib types directly so EmbeddedHarmonyResolver
    /// is always registered before the JIT loads 0Harmony.
    /// </summary>
    public sealed class ModEntryPoint : MonoBehaviour
    {
        private string _modDir;

        private void Awake()
        {
            Assembly asm = GetType().Assembly;
            string location = asm.Location;
            _modDir = string.IsNullOrEmpty(location) ? string.Empty : Path.GetDirectoryName(location);

            EmbeddedHarmonyResolver.Register(asm, _modDir);
            InitializeRuntime();
        }

        private void InitializeRuntime()
        {
            Debug.Log("[UniversalWeaponModFramework] Initializing (dir: " + _modDir + ")");
            UniversalWeaponModRegistry.LoadAllFromDirectory(_modDir);
            UniversalWeaponModPatcher.ResetPatchedCaches();
            InstallHarmonyPatches();
        }

        // Kept in a separate non-inlined helper so Awake/InitializeRuntime never triggers early HarmonyLib JIT.
        [MethodImpl(MethodImplOptions.NoInlining)]
        private static void InstallHarmonyPatches()
        {
            UniversalWeaponModHarmony.Install();
        }

        private void OnDestroy()
        {
            UninstallHarmonyPatches();
        }

        [MethodImpl(MethodImplOptions.NoInlining)]
        private static void UninstallHarmonyPatches()
        {
            UniversalWeaponModHarmony.Uninstall();
        }
    }
}
