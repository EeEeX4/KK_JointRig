# KK_JointRig / KKS_JointRig

**English** · [简体中文](README.zh-CN.md) · [日本語](README.ja.md) · [한국어](README.ko.md)

**Joint corrections for Koikatsu (KK) and Koikatsu Sunshine (KKS)** · 1.0.4 Hotfix

[Source](https://github.com/EeEeX4/KK_JointRig/releases/download/v1.0.4/JointRig_1.0.4_source.zip) · [Release notes](CHANGELOG.md) · [GPL-3.0](LICENSE)

KK_JointRig shapes the contours around joints as a character moves. In a deep squat, it rounds the front of the knee while keeping the thigh and calf in contact behind it. It softens the hollow where the thigh meets the hip during a high leg lift and lets the collarbone follow a raised arm. Fitted clothing follows the body to reduce clipping at elbows and knees.

Supports standard male and female characters in the main game, character editor and Studio. Install only the package for your game.

| Game | Download | Guide | DLL |
| --- | --- | --- | --- |
| **KK** | [KK_JointRig_1.0.4.zip](https://github.com/EeEeX4/KK_JointRig/releases/download/v1.0.4/KK_JointRig_1.0.4.zip) | [Guide](docs/1.0/Guide.en.txt) | `BepInEx/plugins/KK_JointRig/KK_JointRig.dll` |
| **KKS** | [KKS_JointRig_1.0.4.zip](https://github.com/EeEeX4/KK_JointRig/releases/download/v1.0.4/KKS_JointRig_1.0.4.zip) | [Guide](docs/KKS/1.0/Guide.en.txt) | `BepInEx/plugins/KKS_JointRig/KKS_JointRig.dll` |

![Front and back of the knee in a deep squat](docs/1.0/squat-grid40-en.png)

**Left** shows the game's built-in corrections. **Right** shows KK_JointRig 1.0 at its default strengths. All four comparisons use DX4 V1.6 in the first outfit in KK Studio. The squat uses the same animation frame in both shots. The other three poses were set by hand using inverse kinematics (IK). Each pair uses the same camera, lighting, pose and in-game joint settings. Only the plugin's master switch changes.

## Installation

1. Install **BepInEx**. Save your scene and close the game, Studio and VR. If KK_JointRig is already installed, back up its DLL and configuration outside the plugins folder.
2. Merge the archive’s `BepInEx` folder into your game directory.
3. Check the DLL path in the table above. Remove any old `KKS_KneeRig.dll` before installing KKS_JointRig. Keep one active copy per game.

| Where | Open the panel |
| --- | --- |
| Main game or character editor | Press **Left Ctrl + K** |
| Studio | Click **RIG** at the lower left. Check KKAPI (KK) / KKSAPI (KKS) if the button is missing. |
| BepInEx Configuration Manager | Press **F1** and search for **Show joint panel**. |

## Getting started

Check that the panel says **Enabled** and play a motion at the default settings. To compare the two sides, pause in Studio, select a character and toggle a joint on just one side.

![English panel with target selection, joint switches and strength controls](docs/1.0/panel-en.png)

- **Target** lets you choose global settings or a single character. Individual settings last until you reload that character. Click **Reset** to return to global settings.
- **Joint switches** work independently. Click a joint on the diagram to toggle it. L and R refer to the character's own left and right.
- **Game settings** stay intact. KK_JointRig controls each enabled joint even if its built-in correction is off. Turn a joint off to return it to its original game setting. Disabling the plugin releases all joints.
- **Panel controls** let you drag the title at the upper left to move the window. Use − / + to resize it, click the percentage to restore 100%, and choose a language from the adjacent menu. **Hide** closes the panel while corrections stay active.

## How the corrections work

KK_JointRig reads the skeleton and mesh to locate joints and measure their surrounding contours. Helper bones distribute bending and twisting. Skin weights determine how much each vertex follows each bone. Local **BlendShapes** refine areas such as the back of the knee, the underarm and the hip crease. The plugin blends these shapes continuously as the pose changes.

### Knees

Each leg has separate pivot points for the front and back of the knee based on leg shape and bend angle. As the knee bends, the front follows an arc around the kneecap while the back draws inward. A local correction maintains contact between the thigh and calf, so you can adjust **Thigh above knee** independently.

### Hips and thighs

When a leg lifts forward or out to the side, the plugin adjusts helper bones around the hip and buttock. It blends local shapes according to hip flexion, extension and sideways movement. The correction shifts gradually between the buttock and upper thigh to preserve volume and soften sharp angles in deep bends.

![Hip and thigh contours during a high leg lift](docs/1.0/highknee-grid40-en.png)

The right thigh is raised about **136.5°** from straight down. With the knee and ankle IK targets fixed, compare the side of the shorts, the upper thigh and the front of the knee.

### Collarbone, shoulder and underarm

The collarbone follows the direction and height of the upper arm. Underarm helper bones and local skin weights smooth the transition between the arm and torso. With **Keep wrist in place when bending elbow** enabled, the plugin records the wrist position before moving the collarbone, then uses IK to adjust the upper arm and forearm to keep the wrist near that position.

**Shoulder correction with one arm raised**

![Right shoulder with the arm raised and nearly straight](docs/1.0/shoulder-grid40-en.png)

Only the right arm is raised. It stays nearly straight in both images. Use the relaxed left shoulder as a reference when comparing the shoulder line and underarm.

### Elbow and forearm

Several helper bones share the twist of the arm. As the elbow bends, the inner crease closes while a local shape rounds the outer tip. If the elbow still pokes through a sleeve, increase the clearance around it with **Sleeves**.

![Inner crease and outer tip of the right elbow at 150 degrees](docs/1.0/flex150-grid40-en.png)

A straight arm measures 0°. The right elbow measures **150.0°** in both images. The shoulder, elbow and wrist positions match so you can compare the tip, crease and transition from upper arm to forearm.

### Lower back

The plugin measures bending and twisting across three spine segments. It adjusts the rotation, position and scale of helper bones along the back and waist to spread the movement across the torso.

### Fitted clothing

When binding a supported garment, the plugin creates shapes that push the fabric outward locally. Hip movement drives the crotch and leg openings of underwear, knee movement drives the front of stockings, and elbow movement drives the tip and sides of sleeves. Each area has its own slider. The adjustments follow the pose, so layers and unusual cuts can still clip.

## Adjusting strength

All eight values default to **1.0**. Pause on the pose you want to improve, adjust one value at a time in steps of 0.1, then replay the motion. Click a number to type a value. Press Enter to apply or Esc to cancel.

| Setting | Range | When to adjust |
| --- | --- | --- |
| Clavicle motion | 0–1.2 | Lower it if the shoulder shrugs too high. Raise it if the shoulder barely follows the arm. |
| Thigh above knee | 0–1.5 | Raise it for a flat contour or lower it for a bulge above the bent knee. |
| Hip contour | 0–1.0 | Lower it if the area looks too full. At 0 the hip bones still move and the surface correction is off. |
| Hip fold | 0–1.0 | Lower this to soften the crease during high leg lifts or side splits. Hip contour must be above zero. |
| Thigh pull | 0–1.0 | Lower this to reduce stretching at the top of the thigh. Both sliders preserve volume protection and backward extension correction. |
| Underwear | 0–2.5 | Check the crotch and inner leg openings while sitting or lifting a leg. |
| Stockings | 0–2.5 | Check the front of the knee in a deep bend. |
| Sleeves | 0–2.5 | Check the tip and sides of the elbow with arms crossed. |

Enable **Reduce clothing clipping** and the corresponding joint on the affected side. Raise the value if skin shows through, lower it if fabric floats away, or set it to 0 to disable that adjustment.

## Limitations and feedback

Deep knee bends, wide leg spreads and layered clothing can still cause creases, sudden movement or clipping. Please include your setup, body proportions, reproduction steps and matching screenshots with corrections on and off. A short video helps with motion issues.

Click **Export dump** and reproduce the issue within 12 seconds. Click **Stop & save** to finish early. Files go into the `dump` folder in the game directory. Check character names, plugin lists and mesh data before sharing.

Panel exports temporarily track mesh replacements on the selected character. Start the export before reproducing the issue. Search for `MESH_WRITE` to find the assembly and method that assigned the mesh. Unknown means there is insufficient evidence. Snapshots and earlier history cannot identify past writers.

## Uninstalling

Close the game and Studio, then remove the DLL listed above for your game. Keep `BepInEx/config/kk.kneerig.cfg` to retain your settings.

## License

The KK_JointRig plugin code is licensed under the [GNU General Public License v3.0](LICENSE) (GPL-3.0-only). Third-party assets remain subject to their respective licenses.

## For plugin developers

If your plugin modifies body or clothing meshes, see the [mesh compatibility guide (English)](COMPATIBILITY.md).
