Add-Type -AssemblyName System.Drawing

function Probe-Alpha([string]$path) {
    $bmp = [System.Drawing.Bitmap]::FromFile($path)
    $w = $bmp.Width; $h = $bmp.Height
    $data = $bmp.LockBits((New-Object System.Drawing.Rectangle 0,0,$w,$h),
        [System.Drawing.Imaging.ImageLockMode]::ReadOnly,
        [System.Drawing.Imaging.PixelFormat]::Format32bppArgb)
    $stride = [Math]::Abs($data.Stride)
    $bytes = New-Object byte[] ($stride * $h)
    [Runtime.InteropServices.Marshal]::Copy($data.Scan0, $bytes, 0, $bytes.Length)
    $bmp.UnlockBits($data)
    $bmp.Dispose()

    $bands = @{}
    foreach ($k in 1,10,20,28,40,60,80,110,128,180,255) { $bands["a<$k"] = 0 }
    $maxA = 0; $hist = @{}
    for ($y=0; $y -lt $h; $y++) {
        for ($x=0; $x -lt $w; $x++) {
            $a = $bytes[$y*$stride + $x*4 + 3]
            if ($a -gt $maxA) { $maxA = $a }
            $hist[$a] = 1 + $hist[$a]
        }
    }
    $total = $w * $h
    $report = @()
    $report += "size=${w}x${h} maxAlpha=$maxA"
    $sum = 0
    foreach ($t in 1,10,20,28,40,60,80,110,128,180) {
        $c = 0
        foreach ($kv in $hist.GetEnumerator()) { if ($kv.Key -lt $t) { $c += $kv.Value } }
        $report += ("alpha<{0}: {1:P1}" -f $t, ($c / $total))
    }
    # 边缘行/列的不透明像素比例
    $edgeInfo = @()
    foreach ($row in 0,($h-1)) {
        $c = 0
        for ($x=0; $x -lt $w; $x++) { if ($bytes[$row*$stride + $x*4 + 3] -gt 20) { $c++ } }
        $edgeInfo += ("row{0}={1}" -f $row, $c)
    }
    foreach ($col in 0,($w-1)) {
        $c = 0
        for ($y=0; $y -lt $h; $y++) { if ($bytes[$y*$stride + $col*4 + 3] -gt 20) { $c++ } }
        $edgeInfo += ("col{0}={1}" -f $col, $c)
    }
    $report += ($edgeInfo -join ' ')
    # 高频 alpha 值（判断底板 alpha）
    $top = $hist.GetEnumerator() | Sort-Object Value -Descending | Select-Object -First 5
    $report += ('topAlpha=' + (($top | ForEach-Object { "$($_.Key):$([math]::Round($_.Value / $total, 3))" }) -join ', '))
    return $report
}

(Probe-Alpha 'D:\GlassDeck\userdata\icons-cache\raw\5690DAF84BAD35F2CC24FBAD.png') -join "`n" |
    Set-Content 'D:\GlassDeck\cache\alpha_probe.txt' -Encoding UTF8
