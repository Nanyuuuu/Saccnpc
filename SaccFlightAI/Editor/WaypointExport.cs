using System;
using System.IO;
using System.Linq;
using UnityEditor;
using UnityEngine;
using UdonSharp;

namespace SaccFlightAI.Editor
{
    public static class WaypointExport
    {
        [MenuItem("SaccFlightAI/Export v0.4.0 Release Package")]
        public static void ExportMenu()
        {
            Run();
        }

        public static void Run()
        {
            string report = Path.GetFullPath("waypoint-flight-checks.txt");
            if (!File.Exists(report) || !File.ReadAllText(report).Contains("Errors=0"))
                throw new InvalidOperationException("Flight checks must pass before exporting usable package.");
            string output = Environment.GetEnvironmentVariable("SACC_AP_EXPORT_DIRECTORY");
            if (string.IsNullOrEmpty(output)) output = Path.GetFullPath("Export");
            Directory.CreateDirectory(output);
            UdonSharpProgramAsset.CompileAllCsPrograms(true, false);
            if (UdonSharpProgramAsset.AnyUdonSharpScriptHasError()) throw new InvalidOperationException("Runtime Udon compilation failed");
            AssetDatabase.SaveAssets();
            if (!AssetDatabase.IsValidFolder("Assets/SaccFlightAI/Udon/Compiled")) AssetDatabase.CreateFolder("Assets/SaccFlightAI/Udon", "Compiled");
            // 仅归集插件自身的编译资产，不把 Sacc 或 SDK 重新打包。
            foreach (string program in AssetDatabase.FindAssets("t:UdonSharpProgramAsset", new[] { "Assets/SaccFlightAI/Udon" }))
            {
                string path = AssetDatabase.GUIDToAssetPath(program);
                foreach (string dependency in AssetDatabase.GetDependencies(path, false))
                {
                    if (!dependency.StartsWith("Assets/SerializedUdonPrograms/")) continue;
                    string destination = "Assets/SaccFlightAI/Udon/Compiled/" + Path.GetFileName(dependency);
                    string error = AssetDatabase.MoveAsset(dependency, destination);
                    if (!string.IsNullOrEmpty(error)) throw new InvalidOperationException(error);
                }
            }
            AssetDatabase.SaveAssets();
            string[] files = AssetDatabase.GetAllAssetPaths().Where(path => path.StartsWith("Assets/SaccFlightAI/") &&
                !path.StartsWith("Assets/SaccFlightAI/Tests/") && !AssetDatabase.IsValidFolder(path)).ToArray();
            string package = Path.Combine(output, "SaccFlightAI-AP-v0.4.0.unitypackage");
            AssetDatabase.ExportPackage(files, package, ExportPackageOptions.Default);
            File.WriteAllText(Path.Combine(output, "runtime-compile-export.txt"),
                "Runtime Udon compile PASS\nPlugin package export PASS\nNo SDK/Sacc dependency copies; no upload or publication.\n");
            Debug.Log("WAYPOINT_PACKAGE_EXPORT_PASS " + package);
        }
    }
}
