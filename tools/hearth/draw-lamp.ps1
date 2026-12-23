# eve's wallpaper, drawn rather than downloaded: a desk lamp low on the right throwing a warm pool over a dark desk at night, with an open
# notebook, a pen and a mug, and the left side left dark so desktop icons read. No people, no words, no known artwork.

param(
	[Parameter(Mandatory = $true)]
	[string]$Path,
	[int]$Width = 3840,
	[int]$Height = 2160
)

$ErrorActionPreference = 'Stop'
Add-Type -AssemblyName System.Drawing

$bitmap = New-Object System.Drawing.Bitmap $Width, $Height
$canvas = [System.Drawing.Graphics]::FromImage($bitmap)
$canvas.SmoothingMode = 'AntiAlias'
$canvas.InterpolationMode = 'HighQualityBicubic'

function Color([int]$Alpha, [int]$Red, [int]$Green, [int]$Blue) { [System.Drawing.Color]::FromArgb($Alpha, $Red, $Green, $Blue) }
# Everything is placed as a share of the picture, so another size draws the same scene.
function X([double]$Share) { [single]($Width * $Share) }
function Y([double]$Share) { [single]($Height * $Share) }

try {
	# The room: near-black on the left, deep blue toward the lamp.
	$room = New-Object System.Drawing.Drawing2D.LinearGradientBrush (New-Object System.Drawing.Rectangle 0, 0, $Width, $Height), (Color 255 5 6 12), (Color 255 14 20 40), 0.0
	$canvas.FillRectangle($room, 0, 0, $Width, $Height)

	# The desk: dark wood across the lower third, warmer near the lamp.
	$deskTop = Y 0.66
	$desk = New-Object System.Drawing.Drawing2D.LinearGradientBrush (New-Object System.Drawing.RectangleF 0, $deskTop, $Width, ($Height - $deskTop)), (Color 255 10 7 6), (Color 255 46 28 18), 0.0
	$canvas.FillRectangle($desk, 0, $deskTop, $Width, $Height - $deskTop)
	$grain = New-Object System.Drawing.Pen (Color 18 120 80 50), (Y 0.002)
	for ($line = 1; $line -le 9; $line++) {
		$y = $deskTop + ($Height - $deskTop) * $line / 10
		$canvas.DrawBezier($grain, 0, $y, (X 0.3), ($y - (Y 0.01)), (X 0.6), ($y + (Y 0.012)), $Width, $y)
	}

	# The pool of light: an ellipse on the desk under the shade, amber at its heart and gone at its edge.
	$poolCentre = New-Object System.Drawing.PointF (X 0.72), (Y 0.74)
	$poolPath = New-Object System.Drawing.Drawing2D.GraphicsPath
	$poolPath.AddEllipse((X 0.44), (Y 0.58), (X 0.56), (Y 0.34))
	$pool = New-Object System.Drawing.Drawing2D.PathGradientBrush $poolPath
	$pool.CenterPoint = $poolCentre
	$pool.CenterColor = Color 150 255 176 82
	$pool.SurroundColors = @(Color 0 255 176 82)
	$canvas.FillPath($pool, $poolPath)

	# The glow in the air around the shade.
	$glowPath = New-Object System.Drawing.Drawing2D.GraphicsPath
	$glowPath.AddEllipse((X 0.62), (Y 0.22), (X 0.3), (Y 0.5))
	$glow = New-Object System.Drawing.Drawing2D.PathGradientBrush $glowPath
	$glow.CenterPoint = New-Object System.Drawing.PointF (X 0.79), (Y 0.44)
	$glow.CenterColor = Color 70 255 190 110
	$glow.SurroundColors = @(Color 0 255 190 110)
	$canvas.FillPath($glow, $glowPath)

	# The lamp: base, arm and a cone of a shade tipped toward the desk.
	$metal = New-Object System.Drawing.SolidBrush (Color 255 24 22 26)
	$armPen = New-Object System.Drawing.Pen (Color 255 30 28 32), (X 0.006)
	$canvas.FillEllipse($metal, (X 0.83), (Y 0.705), (X 0.07), (Y 0.025))
	$canvas.DrawLine($armPen, (X 0.865), (Y 0.715), (X 0.885), (Y 0.42))
	$canvas.DrawLine($armPen, (X 0.885), (Y 0.42), (X 0.82), (Y 0.36))
	$shade = New-Object System.Drawing.Drawing2D.GraphicsPath
	$shade.AddPolygon(@(
		(New-Object System.Drawing.PointF (X 0.80), (Y 0.33)), (New-Object System.Drawing.PointF (X 0.84), (Y 0.37)),
		(New-Object System.Drawing.PointF (X 0.80), (Y 0.48)), (New-Object System.Drawing.PointF (X 0.72), (Y 0.42))))
	$canvas.FillPath($metal, $shade)
	$bulb = New-Object System.Drawing.SolidBrush (Color 230 255 214 150)
	$canvas.FillEllipse($bulb, (X 0.755), (Y 0.425), (X 0.035), (Y 0.03))

	# The notebook, open in the light: two pages, warm white with faint rules.
	$page = New-Object System.Drawing.SolidBrush (Color 235 236 222 196)
	$fold = New-Object System.Drawing.Pen (Color 120 150 120 90), (Y 0.002)
	$left = @((New-Object System.Drawing.PointF (X 0.55), (Y 0.78)), (New-Object System.Drawing.PointF (X 0.64), (Y 0.765)),
		(New-Object System.Drawing.PointF (X 0.655), (Y 0.83)), (New-Object System.Drawing.PointF (X 0.555), (Y 0.85)))
	$right = @((New-Object System.Drawing.PointF (X 0.64), (Y 0.765)), (New-Object System.Drawing.PointF (X 0.73), (Y 0.775)),
		(New-Object System.Drawing.PointF (X 0.75), (Y 0.845)), (New-Object System.Drawing.PointF (X 0.655), (Y 0.83)))
	$canvas.FillPolygon($page, $left)
	$canvas.FillPolygon($page, $right)
	$canvas.DrawLine($fold, (X 0.64), (Y 0.765), (X 0.655), (Y 0.83))
	$rule = New-Object System.Drawing.Pen (Color 50 90 110 150), (Y 0.0012)
	for ($row = 1; $row -le 6; $row++) {
		$share = $row / 7
		$canvas.DrawLine($rule, (X (0.553 + 0.003 * $share)), (Y (0.78 + 0.07 * $share)), (X (0.642 + 0.015 * $share)), (Y (0.765 + 0.065 * $share)))
		$canvas.DrawLine($rule, (X (0.642 + 0.015 * $share)), (Y (0.765 + 0.065 * $share)), (X (0.73 + 0.02 * $share)), (Y (0.775 + 0.07 * $share)))
	}

	# The pen, across the right-hand page.
	$penBody = New-Object System.Drawing.Pen (Color 255 20 30 50), (Y 0.007)
	$penBody.StartCap = 'Triangle'
	$canvas.DrawLine($penBody, (X 0.68), (Y 0.835), (X 0.745), (Y 0.8))

	# The mug, behind the notebook on the left of the light, its rim catching it.
	$mug = New-Object System.Drawing.SolidBrush (Color 255 60 34 26)
	$canvas.FillRectangle($mug, (X 0.49), (Y 0.68), (X 0.04), (Y 0.09))
	$canvas.FillEllipse($mug, (X 0.49), (Y 0.755), (X 0.04), (Y 0.025))
	$rim = New-Object System.Drawing.Pen (Color 200 255 190 120), (Y 0.003)
	$canvas.DrawEllipse($rim, (X 0.49), (Y 0.67), (X 0.04), (Y 0.022))
	$handle = New-Object System.Drawing.Pen (Color 255 60 34 26), (X 0.006)
	$canvas.DrawArc($handle, (X 0.52), (Y 0.695), (X 0.022), (Y 0.045), -90, 180)

	# Dust in the light, the same specks every time.
	$random = New-Object System.Random 23
	for ($speck = 0; $speck -lt 140; $speck++) {
		$x = X (0.68 + 0.2 * $random.NextDouble())
		$y = Y (0.38 + 0.36 * $random.NextDouble())
		$size = Y (0.0008 + 0.0018 * $random.NextDouble())
		$dust = New-Object System.Drawing.SolidBrush (Color ([int](40 + 120 * $random.NextDouble())) 255 214 160)
		$canvas.FillEllipse($dust, $x, $y, $size, $size)
		$dust.Dispose()
	}

	$folder = Split-Path -Parent $Path
	if ($folder -and -not (Test-Path $folder)) { New-Item -ItemType Directory -Path $folder -Force | Out-Null }
	$bitmap.Save($Path, [System.Drawing.Imaging.ImageFormat]::Png)
}
finally {
	$canvas.Dispose()
	$bitmap.Dispose()
}
