# Regenerates the MSIX logo images in packaging/msix/Assets from the app icon.
# Each image comes from the smallest icon frame at least as large. Only the 300 px tile is enlarged,
# from the 256 px frame.
param(
    [string]$Icon = "$PSScriptRoot\..\src\FolioEdit\Assets\FolioEdit.ico",
    [string]$Output = "$PSScriptRoot\..\packaging\msix\Assets"
)
$ErrorActionPreference = 'Stop'
Add-Type -AssemblyName System.Drawing
Add-Type -ReferencedAssemblies System.Drawing -TypeDefinition @'
using System;
using System.Collections.Generic;
using System.Drawing;
using System.Drawing.Drawing2D;
using System.Drawing.Imaging;
using System.IO;
using System.Runtime.InteropServices;

public static class StoreIcon {
    // Returns every frame of the .ico keyed by its width. Frames are PNG or 32-bit bottom-up DIB.
    public static SortedDictionary<int, Bitmap> Frames(string path) {
        byte[] data = File.ReadAllBytes(path);
        var frames = new SortedDictionary<int, Bitmap>();
        int count = BitConverter.ToUInt16(data, 4);
        for (int i = 0; i < count; i++) {
            int entry = 6 + 16 * i;
            int size = BitConverter.ToInt32(data, entry + 8), offset = BitConverter.ToInt32(data, entry + 12);
            Bitmap frame;
            if (data[offset] == 0x89 && data[offset + 1] == 0x50) {
                using (var image = Image.FromStream(new MemoryStream(data, offset, size)))
                    frame = new Bitmap(image);
            } else {
                int width = BitConverter.ToInt32(data, offset + 4), bits = BitConverter.ToUInt16(data, offset + 14);
                if (bits != 32) throw new InvalidDataException("Only 32-bit icon frames are supported.");
                int header = BitConverter.ToInt32(data, offset);
                frame = new Bitmap(width, width, PixelFormat.Format32bppArgb);
                var locked = frame.LockBits(new Rectangle(0, 0, width, width), ImageLockMode.WriteOnly, PixelFormat.Format32bppArgb);
                for (int y = 0; y < width; y++)
                    Marshal.Copy(data, offset + header + (width - 1 - y) * width * 4, locked.Scan0 + y * locked.Stride, width * 4);
                frame.UnlockBits(locked);
            }
            frames[frame.Width] = frame;
        }
        return frames;
    }

    public static void Save(SortedDictionary<int, Bitmap> frames, int size, string path) {
        Bitmap source = null;
        foreach (var pair in frames) { source = pair.Value; if (pair.Key >= size) break; }
        using (var target = new Bitmap(size, size, PixelFormat.Format32bppArgb)) {
            using (var g = Graphics.FromImage(target))
            using (var wrap = new ImageAttributes()) {
                wrap.SetWrapMode(WrapMode.TileFlipXY);
                g.CompositingMode = CompositingMode.SourceCopy;
                g.InterpolationMode = InterpolationMode.HighQualityBicubic;
                g.PixelOffsetMode = PixelOffsetMode.HighQuality;
                g.DrawImage(source, new Rectangle(0, 0, size, size), 0, 0, source.Width, source.Height, GraphicsUnit.Pixel, wrap);
            }
            target.Save(path, ImageFormat.Png);
        }
    }
}
'@
$frames = [StoreIcon]::Frames((Resolve-Path $Icon).Path)
New-Item $Output -ItemType Directory -Force | Out-Null
Get-ChildItem $Output -Filter *.png | Remove-Item
$out = (Resolve-Path $Output).Path
# Logical sizes at 100% and their scale-qualified pixel sizes.
$scales = 100, 125, 150, 200
foreach ($logo in @(@{ Name = 'Square44x44Logo'; Size = 44 }, @{ Name = 'Square150x150Logo'; Size = 150 }, @{ Name = 'StoreLogo'; Size = 50 })) {
    foreach ($scale in $scales) {
        [StoreIcon]::Save($frames, [int][Math]::Round($logo.Size * $scale / 100, [MidpointRounding]::AwayFromZero), "$out\$($logo.Name).scale-$scale.png")
    }
}
# Taskbar, Start and Explorer pick exact pixel sizes. The icon carries its own background, so the plated
# and unplated forms are the same image.
foreach ($size in 16, 24, 32, 48, 256) {
    foreach ($form in '', '_altform-unplated', '_altform-lightunplated') {
        [StoreIcon]::Save($frames, $size, "$out\Square44x44Logo.targetsize-$size$form.png")
    }
}
Get-ChildItem $out -Filter *.png | Sort-Object Name | ForEach-Object { $_.Name }
