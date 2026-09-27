param([string]$Path, [string]$Out)
Add-Type -TypeDefinition @'
using System;
using System.IO;
using System.Text;
public class PbDump {
  public static string Dump(string path){
    var b = File.ReadAllBytes(path);
    var sb = new StringBuilder();
    int pos = 0; int rec = 0;
    while(pos < b.Length){
      long key; if(!Varint(b, ref pos, out key)) break;
      int fn = (int)(key >> 3), wt = (int)(key & 7);
      if(wt == 2){
        long len; if(!Varint(b, ref pos, out len)) break;
        int end = pos + (int)len;
        sb.AppendLine("=== REC " + (rec++) + " (top f" + fn + ", len " + len + ") ===");
        DumpMsg(b, pos, end, sb, "  ");
        pos = end;
      } else if(wt == 0){ long v; Varint(b, ref pos, out v); sb.AppendLine("TOP varint f=" + fn + " v=" + v); }
      else if(wt == 5){ pos += 4; }
      else if(wt == 1){ pos += 8; }
      else break;
    }
    return sb.ToString();
  }
  static void DumpMsg(byte[] b, int start, int end, StringBuilder sb, string ind){
    int pos = start;
    while(pos < end){
      long key; if(!Varint(b, ref pos, out key)) return;
      int fn = (int)(key >> 3), wt = (int)(key & 7);
      if(wt == 0){ long v; if(!Varint(b, ref pos, out v)) return; sb.AppendLine(ind + "f" + fn + " varint=" + v); }
      else if(wt == 5){ var f = BitConverter.ToSingle(b, pos); pos += 4; sb.AppendLine(ind + "f" + fn + " float=" + f.ToString("F3")); }
      else if(wt == 1){ var d = BitConverter.ToDouble(b, pos); pos += 8; sb.AppendLine(ind + "f" + fn + " double=" + d.ToString("F3")); }
      else if(wt == 2){
        long len; if(!Varint(b, ref pos, out len)) return;
        int e2 = pos + (int)len;
        var s = TryStr(b, pos, e2);
        if(s != null) sb.AppendLine(ind + "f" + fn + " str=\"" + s + "\"");
        else { sb.AppendLine(ind + "f" + fn + " msg len=" + len); DumpMsg(b, pos, e2, sb, ind + "  "); }
        pos = e2;
      } else return;
    }
  }
  static readonly Encoding Strict = new UTF8Encoding(false, true);
  static string TryStr(byte[] b, int s, int e){
    if(e <= s) return null;
    string t;
    try { t = Strict.GetString(b, s, e-s); } catch { return null; }
    for(int i=0;i<t.Length;i++){ if(t[i] < 0x20) return null; }
    return t;
  }
  static bool Varint(byte[] b, ref int pos, out long val){
    val = 0; int shift = 0;
    while(pos < b.Length){
      byte c = b[pos++];
      val |= (long)(c & 0x7F) << shift;
      if((c & 0x80) == 0) return true;
      shift += 7; if(shift > 63) return false;
    }
    return false;
  }
}
'@
$txt = [PbDump]::Dump($Path)
[System.IO.File]::WriteAllText($Out, $txt, (New-Object System.Text.UTF8Encoding($false)))
Write-Output ("lines=" + ($txt -split "`n").Count + " -> " + $Out)
