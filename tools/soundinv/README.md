# SoundInv —— 游戏音频资源清单工具

把游戏 pak 里的**全部音频资源**列出来，用于回答"这个音叫什么名字、属于哪一类、有没有独立声音包"。

产物归档在 [`docs/audio/`](../../docs/audio/)，说明见那份 README；这里只说怎么跑。

## 跑法

```powershell
# 1) 列出 pak 里的音频路径（约 10 万条，1~2 分钟）
cd tools/soundinv
dotnet run -c Release -- `
  'E:\Steam\steamapps\common\BlackMythWukong\b1\Content\Paks' `
  '..\..\docs\audio'

# 2) 整理成"事件名 + 分类"表（含 HUD 提示音族）
powershell -NoProfile -ExecutionPolicy Bypass -File make-index.ps1 `
  -PathsFile '..\..\docs\audio\pak-audio-paths.txt' `
  -OutDir    '..\..\docs\audio' `
  -GameDllDir '..\..\csharp\B1CSharpLoader\GameDll'

# 3) 可选：语音/台词事件（需先把 protobuf 数据表转成文本，见 docs/audio/README.md）
powershell -NoProfile -ExecutionPolicy Bypass -File make-index.ps1 `
  -PathsFile '..\..\docs\audio\pak-audio-paths.txt' `
  -OutDir    '..\..\docs\audio' `
  -AkEventDump '<FUStAkEventMarkerDesc.data 的文本转储>'
```

## 依赖

- .NET 8 + `CUE4Parse` 1.2.2（NuGet 自动还原）
- `oo2core_9_win64.dll`（Oodle 解压，可选；目录里没有也能跑，只是某些压缩块读不出）

## 原理（为什么文件名就够用）

黑神话的 Wwise 声音包是**一个事件一个 bank**：

```
b1/Content/00Main/Audio/SoundBank/Event/10/ENM_GYCY_YanJianXi_Voice_ATK_Light_A.bnk
                                          ↑ 文件名就是 Wwise 事件名
b1/Content/00Main/Audio/SFX/Enemy/GYCY/YanJianXi/ENM_GYCY_YanJianXi_ATK_CaiTa.uasset
                              ↑ 目录就是分类（用途）
```

例外：**界面提示音那一族**（`EVT_ui_hud_hint_*`）挤在共用包里（`Init.bnk` / `BNK_System.bnk` /
`BNK_msc_ui_714.bnk`），包名里没有它们，所以要走 `Audio/SFX/**` 的事件资产目录才找得到——
mod 当初是靠在游戏里抓包撞名字，才认出 `xp_gain` / `travelnote_drop` / `itemsmall_drop` 这几个的。
