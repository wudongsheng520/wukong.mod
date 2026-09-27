// SoundInv —— 把游戏 pak 里全部音频资源列成清单（音效事件名 / 声音包 / 音频本体路径）。
//
// 用法：
//   dotnet run -c Release -- [pak目录] [输出目录]
// 默认：
//   pak目录 = <游戏>\b1\Content\Paks
//   输出目录 = 仓库 docs\audio
//
// 产出（由 make-index.ps1 进一步整理成分类表）：
//   <输出目录>\pak-audio-paths.txt  pak 内一切与 Audio 有关的文件路径（约 10 万行）
//   <输出目录>\events-soundbanks.txt  由声音包文件名抽出的 Wwise 事件名
//
// 为什么靠"文件名"就够：黑神话的 Wwise 声音包是「一个事件一个 bank」，
// 文件名叫什么，事件就叫什么（`SoundBank/Event/10/EVT_xxx.bnk`）。
// 例外：界面提示音那一族挤在共用包里（Init.bnk / BNK_System.bnk / BNK_msc_ui_714.bnk），
// 它们的名字要去 `Audio/SFX/**` 的事件资产目录里找（见 make-index.ps1）。
using System.Text;
using CUE4Parse.Compression;
using CUE4Parse.Encryption.Aes;
using CUE4Parse.FileProvider;
using CUE4Parse.UE4.Objects.Core.Misc;
using CUE4Parse.UE4.Versions;

Console.OutputEncoding = Encoding.UTF8;

var paks = args.Length > 0
    ? args[0]
    : @"E:\Steam\steamapps\common\BlackMythWukong\b1\Content\Paks";
var outDir = args.Length > 1 ? args[1] : @"E:\mod\wukong.mod\docs\audio";
Directory.CreateDirectory(outDir);

try
{
    var oodle = Path.Combine(AppContext.BaseDirectory, "oo2core_9_win64.dll");
    if (File.Exists(oodle)) OodleHelper.Initialize(oodle);
}
catch { }

var prov = new DefaultFileProvider(paks, SearchOption.TopDirectoryOnly, false,
    new VersionContainer(EGame.GAME_BlackMythWukong));
prov.Initialize();
// 游戏 pak 的 AES 密钥（与 tools/PakPeek 用的是同一把，公开工具链通用）
prov.SubmitKey(new FGuid(), new FAesKey("A896068444F496956900542A215367688B49B19C2537FCD2743D8585BA1EB128"));

var all = prov.Files.Values.Select(f => f.Path).ToList();
Console.WriteLine("pak 内文件总数: " + all.Count);

var audio = all.Where(p => p.Contains("/Audio/", StringComparison.OrdinalIgnoreCase))
               .OrderBy(p => p, StringComparer.Ordinal).ToList();
File.WriteAllLines(Path.Combine(outDir, "pak-audio-paths.txt"), audio, new UTF8Encoding(false));
Console.WriteLine($"Audio 路径 {audio.Count} 条 → pak-audio-paths.txt");

var evtNames = audio
    .Where(p => p.EndsWith(".bnk", StringComparison.OrdinalIgnoreCase)
                && p.Contains("/SoundBank/Event/", StringComparison.OrdinalIgnoreCase))
    .Select(Path.GetFileNameWithoutExtension)
    .Where(n => !string.IsNullOrWhiteSpace(n))
    .Distinct(StringComparer.Ordinal).OrderBy(n => n, StringComparer.Ordinal).ToList();
File.WriteAllLines(Path.Combine(outDir, "events-soundbanks.txt"), evtNames, new UTF8Encoding(false));
Console.WriteLine($"声音包事件名 {evtNames.Count} 条 → events-soundbanks.txt");

Console.WriteLine("--- Audio 一级子目录 ---");
foreach (var g in audio.GroupBy(p =>
         {
             var i = p.IndexOf("/Audio/", StringComparison.OrdinalIgnoreCase) + 7;
             var rest = p.Substring(i);
             var j = rest.IndexOf('/');
             return j < 0 ? rest : rest.Substring(0, j);
         }).OrderByDescending(g => g.Count()))
    Console.WriteLine($"{g.Count(),8}  {g.Key}");
