Add-Type -AssemblyName System.Drawing
Add-Type @"
using System;
using System.Collections.Generic;
using System.Drawing;
using System.Drawing.Imaging;
using System.Runtime.InteropServices;
using System.Threading;
public class DockFlash {
  [DllImport("user32.dll")] public static extern bool SetCursorPos(int x, int y);
  [DllImport("user32.dll")] public static extern void mouse_event(uint f, int dx, int dy, uint d, IntPtr e);

  static List<double> _means = new List<double>();
  static volatile bool _run;

  static Bitmap Grab(int x, int y, int w, int h) {
    var bmp = new Bitmap(w, h, PixelFormat.Format32bppArgb);
    using (var g = Graphics.FromImage(bmp)) g.CopyFromScreen(x, y, 0, 0, new Size(w, h));
    return bmp;
  }
  static double Mean(Bitmap bmp) {
    long sum = 0; int n = 0;
    for (int y=2; y<bmp.Height; y+=6) {
      for (int x=2; x<bmp.Width; x+=8) {
        var c = bmp.GetPixel(x, y);
        sum += (c.R + c.G + c.B) / 3;
        n++;
      }
    }
    return (double)sum / Math.Max(1, n);
  }

  static void Grabber(int secs, int x, int y, int w, int h) {
    var sw = System.Diagnostics.Stopwatch.StartNew();
    while (sw.Elapsed.TotalSeconds < secs) {
      try { using (var b = Grab(x,y,w,h)) _means.Add(Mean(b)); } catch { }
      Thread.Sleep(14);
    }
  }

  static void Drag(int x1,int y1,int x2,int y2) {
    SetCursorPos(x1,y1); Thread.Sleep(260);
    mouse_event(0x0002,0,0,0,IntPtr.Zero); Thread.Sleep(160);
    int tx = x2-x1, ty = y2-y1, steps = 45;
    for (int i=1;i<=steps;i++) {
      int dx = (tx*i/steps) - (tx*(i-1)/steps);
      int dy = (ty*i/steps) - (ty*(i-1)/steps);
      mouse_event(0x0001, dx, dy, 0, IntPtr.Zero);
      Thread.Sleep(40);
    }
    Thread.Sleep(600);
    mouse_event(0x0004,0,0,0,IntPtr.Zero);
    Thread.Sleep(700);
  }

  // 鎷栧嚭 Dock 鏈熼棿浠?~14ms 闂撮殧鍙?Dock 鍖哄煙骞冲潎浜害锛屾壘鍑轰寒搴︾獊鍙樺抚
  public static string Run(int dockX, int dockY, int dockW, int dockH, int fromX, int fromY, int toX, int toY) {
    _means.Clear();
    var t = new Thread(() => Grabber(6, dockX, dockY, dockW, dockH));
    t.IsBackground = true; t.Start();
    Thread.Sleep(500);
    Drag(fromX, fromY, toX, toY);
    t.Join();

    var sb = new System.Text.StringBuilder();
    int med = 0;
    var sorted = new List<double>(_means); sorted.Sort();
    if (sorted.Count > 0) med = (int)sorted[sorted.Count/2];
    sb.Append("甯ф暟=" + _means.Count + " 涓綅浜害=" + med + "\n");
    for (int i=0;i<_means.Count;i++) {
      int v = (int)_means[i];
      if (Math.Abs(v - med) > 6) sb.Append(i + ":" + v + " ");
    }
    return sb.ToString();
  }
}
"@
Write-Output ([DockFlash]::Run(765, 934, 389, 86, 947, 971, 1400, 830))


