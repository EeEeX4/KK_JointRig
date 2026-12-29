# KKS_JointRig 1.0.4 Hotfix

Koikatsu Sunshine (KKS) build of JointRig. The KK and KKS targets share the joint solver and use separate game assemblies. Install only the DLL built for your game.

## Build and package

On Windows, install a .NET SDK and Python 3. Use a KKS installation with BepInEx 5 and Studio. Run these commands at the source root, replacing the sample game directory as needed.

```powershell
.\build_kks.ps1 -GameRoot 'E:\KKS'
python -B tools/package_release.py --kks dist/1.0.4/KKS_JointRig_1.0.4.zip
```

The build defines `KKS`, targets Unity 2019.4, and reads references from `CharaStudio_Data/Managed` and `BepInEx/core`. The package contains the license, four localized guides, and one DLL at `BepInEx/plugins/KKS_JointRig/KKS_JointRig.dll`.

## Upgrading and troubleshooting

Close the game and Studio. Back up `BepInEx/config/kk.kneerig.cfg` and any previous DLL. Move any older `KKS_KneeRig.dll` out of the plugins directory before installing. Both builds use the same BepInEx ID, `kk.kneerig`. Keep your existing configuration.

Use **Left Ctrl + K** during gameplay or in the character editor. In Studio, use **RIG** with KKSAPI, or open the panel through Configuration Manager. Check `BepInEx/LogOutput.log` for a single `KKS_JointRig` load and `BepInEx/KKS_JointRig.log` for joint binding diagnostics.

The code is licensed under GPL-3.0-only. Game assemblies, BepInEx, and optional plugins are supplied by the local installation.
