# JointRig

## 1.0.4 Hotfix · KK & KKS

### English

**1.0.4 Hotfix · DLL file version 1.0.4.1**

- Fixed gradual waist twisting in Character Maker when JointRig's waist correction and Soma Dynamics' belly physics were both active. This could cause dark seams or inward folds at the waist of fitted clothing. Both effects can stay enabled.

**Studio fixes in 1.0.4**

- Fixed an issue in Studio where a male character’s body could disappear when loading another scene or reloading the current scene with JointRig enabled.
- Fixed a related issue where joint corrections could be skipped when a scene loaded multiple male characters using the same body mesh. Each character now gets an independent copy of the affected mesh.

**Upgrade** — Close the game, Studio and VR. Back up the existing plugin and configuration. Install `KK_JointRig_1.0.4.zip` for KK or `KKS_JointRig_1.0.4.zip` for KKS. Merge the archive’s `BepInEx` folder into the game directory. Keep your existing `BepInEx/config/kk.kneerig.cfg` and only one active JointRig DLL per game.

---

### 中文

**1.0.4 热修复 · DLL 文件版本 1.0.4.1**

- 修复在角色编辑器中同时开启 JointRig 腰部补正和 Soma Dynamics 腹部物理时，长时间静置会导致腰部逐渐扭转、贴身衣物腰线出现黑缝或向内翻折的问题。两项功能可以同时开启。

**1.0.4 工作室修复**

- 修复在工作室开启 JointRig 后，切换场景或重新加载当前场景时，男性角色身体可能消失的问题。
- 修复加载包含多名男性角色的场景时，因共用身体网格而可能跳过关节补正的问题。现在每名角色都会使用受影响网格的独立副本。

**升级方法**　关闭游戏、工作室和 VR，备份原插件和配置。KK 使用 `KK_JointRig_1.0.4.zip`，KKS 使用 `KKS_JointRig_1.0.4.zip`。将安装包内的 `BepInEx` 文件夹合并到游戏目录，保留原配置 `BepInEx/config/kk.kneerig.cfg`。每个游戏只保留一个启用的 JointRig DLL。

## 1.0.3 · KK & KKS

### English

#### Hip and thigh controls

Open **Strength and clothing fit** in the JointRig panel. Both new sliders work globally or per character. They range from **0.00 to 1.00** and default to **1.00**, preserving the existing look.

- Lower **Hip fold** to soften the crease under the buttock during high leg lifts or side splits. This slider has no effect when **Hip contour** is zero.
- Lower **Thigh pull** to reduce stretching at the top of the thigh. Clothing weighted to the same hip and thigh bones follows the adjustment.

Both sliders leave volume protection and backward leg extension correction intact.

#### Fixes and compatibility

- Fixed mixed-language labels in the JointRig panel when XUnity AutoTranslator is active. Other windows keep their translation settings.
- Improved how JointRig restores joint corrections after body or stocking meshes are replaced. Shared meshes and helper bones still in use by another renderer are protected during cleanup.
- Improved compatibility with third-party plugins.

#### Upgrade

Close the game, Studio and VR. Back up your DLL and configuration. Install only `KK_JointRig_1.0.3.zip` for KK or `KKS_JointRig_1.0.3.zip` for KKS. Merge the archive’s `BepInEx` folder into the game directory and keep `BepInEx/config/kk.kneerig.cfg`. Keep only one active JointRig DLL per game.

### 中文

#### 臀腿调节

在 JointRig 面板展开“修正强度与衣物防穿模”。新增的两个滑条均可全局设置或按角色单独调整，范围 **0.00–1.00**，默认 **1.00**，保留原有效果。

- **臀腿折纹强度**　高抬腿或向两侧分腿时，如果臀腿交界的折纹太深，可调低此项。“髋部凹陷矫正”为 0 时，此项不生效。
- **腿根牵拉强度**　如果大腿根部显得拉伸过度，可调低此项。使用相同臀腿骨骼权重的衣物也会随之调整。

这两项都不影响臀部体积保护和腿部后伸修正。

#### 修复与兼容性

- 修复开启 XUnity AutoTranslator 后，JointRig 面板混合显示多种语言的问题。其他窗口仍按原设置翻译。
- 改进身体或丝袜网格替换后的关节补正恢复流程。清理时会保护仍在共享的网格和其他渲染器正在使用的辅助骨骼。
- 增加第三方插件的兼容性。

#### 升级方法

关闭游戏、工作室和 VR，备份旧版 DLL 和配置。KK 请选择 `KK_JointRig_1.0.3.zip`，KKS 请选择 `KKS_JointRig_1.0.3.zip`。将安装包内的 `BepInEx` 文件夹合并到游戏目录，保留原配置 `BepInEx/config/kk.kneerig.cfg`。每个游戏只保留一个启用的 JointRig DLL。

---

## 1.0.2 · KK & KKS

### English

JointRig 1.0.2 supports Koikatsu (KK) and Koikatsu Sunshine (KKS). Download **one** package for your game.

- **KK** — [KK_JointRig_1.0.2.zip](https://github.com/EeEeX4/KK_JointRig/releases/download/v1.0.2/KK_JointRig_1.0.2.zip)
- **KKS** — [KKS_JointRig_1.0.2.zip](https://github.com/EeEeX4/KK_JointRig/releases/download/v1.0.2/KKS_JointRig_1.0.2.zip)

#### Changes

- Fixed a problem where the knee could poke through stockings after another plugin replaced the mesh or restored the original. JointRig now reapplies the correction when the mesh and its bone bindings are compatible.
- **Export dump** now records which plugin assembly and method directly replaced a mesh when the caller can be identified. Start the export before reproducing the issue, then search for `MESH_WRITE`. Tracking stops when the recording ends.

#### Installation

Save your work and close the game, Studio and VR. Back up the previous DLL and configuration, then merge the package’s `BepInEx` folder into the game directory. Keep `BepInEx/config/kk.kneerig.cfg`. If you used the KKS test build, remove any old `KKS_KneeRig.dll` from the plugins folder. Keep one active JointRig DLL per game.

### 中文

JointRig 1.0.2 支持 Koikatsu（KK）和 Koikatsu Sunshine（KKS）。请按游戏版本选择一个安装包。

- **KK** — [KK_JointRig_1.0.2.zip](https://github.com/EeEeX4/KK_JointRig/releases/download/v1.0.2/KK_JointRig_1.0.2.zip)
- **KKS** — [KKS_JointRig_1.0.2.zip](https://github.com/EeEeX4/KK_JointRig/releases/download/v1.0.2/KKS_JointRig_1.0.2.zip)

#### 更新内容

- 修复其他插件替换或还原丝袜网格后，屈膝时膝盖可能穿出丝袜的问题。网格和骨骼绑定兼容时，JointRig 会自动重新绑定并恢复表面修正。
- **导出 Dump** 期间可追踪网格替换来源。先开始导出，再复现问题。在文件中搜索 `MESH_WRITE`，可查看捕获到的直接替换网格的插件程序集和方法。记录结束后自动停止追踪。

#### 安装与升级

保存当前进度，关闭游戏、工作室和 VR。备份旧版 DLL 和配置后，将安装包内的 `BepInEx` 文件夹合并到游戏目录。保留原配置 `BepInEx/config/kk.kneerig.cfg`。使用过 KKS 测试版的用户请移出旧的 `KKS_KneeRig.dll`，每个游戏只保留一个启用的 JointRig 插件。

---

## 1.0.1 · KK & KKS

### English

JointRig 1.0.1 supports Koikatsu (KK) and Koikatsu Sunshine (KKS). Download **one** package for your game.

- **KK** — [KK_JointRig_1.0.1.zip](https://github.com/EeEeX4/KK_JointRig/releases/download/v1.0.1/KK_JointRig_1.0.1.zip)
- **KKS** — [KKS_JointRig_1.0.1.zip](https://github.com/EeEeX4/KK_JointRig/releases/download/v1.0.1/KKS_JointRig_1.0.1.zip)

#### Changes

- Added a dedicated KKS build with the same joint corrections and controls as KK.
- Sleeves now expand gradually as the elbow bends, reducing clipping around the elbow tip at moderate angles. Straight arms receive no extra expansion.
- Corrected a gap that could open along sharp sleeve folds during deep bends. Overlapping vertices at a seam now move together.

#### Installation

Save your work and close the game, Studio and VR. Back up the previous DLL and configuration, then merge the package’s `BepInEx` folder into the game directory. Keep `BepInEx/config/kk.kneerig.cfg`. If you used the KKS test build, remove any old `KKS_KneeRig.dll` from the plugins folder. Keep one active JointRig DLL per game.

### 中文

JointRig 1.0.1 支持 Koikatsu（KK）和 Koikatsu Sunshine（KKS）。请按游戏版本选择一个安装包。

- **KK** — [KK_JointRig_1.0.1.zip](https://github.com/EeEeX4/KK_JointRig/releases/download/v1.0.1/KK_JointRig_1.0.1.zip)
- **KKS** — [KKS_JointRig_1.0.1.zip](https://github.com/EeEeX4/KK_JointRig/releases/download/v1.0.1/KKS_JointRig_1.0.1.zip)

#### 更新内容

- 新增 KKS 专用版本，关节补正功能和操作方式与 KK 一致。
- 调整袖子防穿模的生效时机。屈肘时袖子逐渐向外撑开，减少中等弯曲角度下肘尖露肤的问题。手臂伸直时不额外撑开袖子。
- 修复深度屈肘时部分衣袖褶皱处出现细缝的问题。现在接缝两侧位置相同的顶点会一起移动。

#### 安装与升级

保存当前进度，关闭游戏、工作室和 VR。备份旧版 DLL 和配置后，将安装包内的 `BepInEx` 文件夹合并到游戏目录。保留原配置 `BepInEx/config/kk.kneerig.cfg`。使用过 KKS 测试版的用户请移出旧的 `KKS_KneeRig.dll`，每个游戏只保留一个启用的 JointRig 插件。

---

## 1.0 · Koikatsu (KK)

KK_JointRig 1.0 正式版  |  功能说明

- 支持 KK 标准男女角色，加载角色后自动识别骨骼，无需单独设置。
- 关节修正　肩膀和锁骨随抬臂联动，屈肘时可保持手腕位置。腰背、髋部与膝盖会随姿势调整。
- 屈膝与抬腿　根据左右腿体型调整膝侧过渡，保留膝窝贴合。抬腿时兼顾臀腿体积和轮廓连续性。
- 衣物　可分别调节内裤、丝袜和袖子的防穿模幅度。
- 控制　支持全局设置、单个角色设置和左右独立开关。开启的关节由 KK_JointRig 接管，关闭后按游戏原有设置执行。
- 界面　支持简体中文、英语、日语、韩语。可自动选择或手动切换。面板可缩放至 70%–200%。
- 诊断　导出当前快照和最长 12 秒的动作记录。

仅适用于 KK。极端姿势下仍可能出现局部跳动、折痕或衣物穿模。

---

KK_JointRig 1.0  |  Release notes

- KK_JointRig detects standard KK male and female rigs automatically. No extra setup is needed.
- Joints — Shoulders and clavicles follow raised arms. Keep the wrist in place when bending the elbow. Spine, hip and knee corrections respond to the pose.
- Knees and hips — The knee contour adapts to each leg while maintaining contact behind the knee. High leg lifts retain volume around the hips and thighs.
- Clothing — Adjust clipping reduction separately for underwear, stockings and sleeves.
- Controls — Choose global or per-character settings and toggle each side independently. KK_JointRig controls enabled joints. Disabled joints use the game’s own settings.
- Interface — Select English, Simplified Chinese, Japanese or Korean manually or automatically. Scale the panel from 70% to 200%.
- Diagnostics — Export a snapshot and up to 12 seconds of motion data.

KK only. Extreme poses may still cause sudden movement, creases or clipping.

---

KK_JointRig 1.0  |  リリースノート

- KK 標準の男女キャラクターに対応しています。ボーン構成を自動で認識するため、個別の設定は不要です。
- 関節補正　腕の動きに肩と鎖骨が連動します。肘を曲げたときに手首の位置を維持できます。腰・股関節・膝もポーズに合わせて補正します。
- 膝と股関節　左右の脚の形に応じて膝の側面を整え、膝裏の密着感を保ちます。脚を上げたときのお尻と太ももの丸みを保ちます。
- 衣装　下着、ストッキング、袖の貫通対策を個別に調整できます。
- 操作　全体またはキャラクターごとに左右の関節を個別に設定できます。オンにした関節は KK_JointRig が補正し、オフにした関節にはゲーム側の設定が適用されます。
- 表示　日本語、簡体字中国語、英語、韓国語に対応。自動選択と手動切り替えが可能です。倍率は70～200%です。
- 診断　現在の状態と最長12秒間の動作記録を保存できます。

KK 専用です。極端なポーズでは局所的な動きの乱れ、折れ目、衣装の貫通が残る場合があります。

---

KK_JointRig 1.0  |  릴리스 노트

- KK의 기본 남녀 캐릭터를 모두 지원합니다. 뼈대 구조를 자동으로 인식하므로 별도 설정이 필요 없습니다.
- 관절 보정　팔을 들 때 어깨와 쇄골이 함께 움직입니다. 팔꿈치를 굽힐 때 손목 위치를 고정할 수 있습니다. 허리, 골반, 무릎도 자세에 맞춰 보정합니다.
- 무릎과 골반　양쪽 다리의 형태에 맞춰 무릎 옆선을 조절하고 오금의 밀착감을 유지합니다. 다리를 들 때 엉덩이와 허벅지의 볼륨을 살려 줍니다.
- 의상　속옷, 스타킹, 소매의 관통 방지 강도를 따로 조절할 수 있습니다.
- 조작　전체 또는 캐릭터별로 좌우 관절을 따로 설정할 수 있습니다. 켠 관절은 KK_JointRig가 보정하고 끈 관절에는 게임 설정이 적용됩니다.
- 화면　한국어, 중국어 간체, 영어, 일본어를 자동 또는 수동으로 선택합니다. 패널 배율은 70~200%입니다.
- 진단　현재 상태와 최대 12초의 동작 기록을 저장할 수 있습니다.

KK 전용입니다. 극단적인 자세에서는 일부 부위가 튀거나 접히고 의상이 몸을 관통할 수 있습니다.
