using System;
using System.IO;
using MaiMaiUIThemeSwitcher;
using MaiMaiUIThemeSwitcher.Patches;
using MaiMaiUIThemeSwitcher.Runtime;
using MelonLoader;
using UnityEngine;

[assembly: MelonInfo(typeof(MaiMaiUIThemeSwitcherMod), "MaiMaiUIThemeSwitcher", "3.11.2", "MaiMaiUIThemeSwitcher")]
[assembly: MelonGame("sega-interactive", "Sinmai")]

namespace MaiMaiUIThemeSwitcher
{
    public sealed class MaiMaiUIThemeSwitcherMod : MelonMod
    {
        public override void OnInitializeMelon()
        {
            string baseDataDir = Application.dataPath; // e.g. <GameDir>/Sinmai_Data
            DirectoryInfo parentDir = Directory.GetParent(baseDataDir);
            string gameRootDir = parentDir != null ? parentDir.FullName : Environment.CurrentDirectory;

            LoggerInstance.Msg("Initializing MaiMaiUIThemeSwitcher (Target: Sinmai 1.70 Magical)...");

            ThemeController.Initialize(
                gameRootDir,
                baseDataDir,
                msg => LoggerInstance.Msg(msg),
                warn => LoggerInstance.Warning(warn),
                err => LoggerInstance.Error(err));

            GameHooks.ApplyAll(
                HarmonyInstance,
                msg => { if (ThemeController.Config != null && ThemeController.Config.VerboseLog) LoggerInstance.Msg(msg); },
                warn => LoggerInstance.Warning(warn));

            LoggerInstance.Msg("MaiMaiUIThemeSwitcher ready. Main Advertise screen will remain 1.70 default until card/guest entry.");
        }

        public override void OnApplicationQuit()
        {
            ThemeController.Shutdown();
        }
    }
}
