<#
    Erzeugt zwei kleine Bibliotheken (D1, D2) mit künstlichen Videos. Jede Einordnung und fast jeder Befund
    des Abgleichs kommt vor. Keine Datei stammt aus einer echten Bibliothek.

    Aufruf:  powershell -ExecutionPolicy Bypass -File testdaten\Erzeuge-Testdaten.ps1
             -Ziel <Ordner>          Standard: testdaten\bibliothek
             -OhneArbeitsordner      ohne Konvertierung, Temp und ActiveConverts

    Dolby Vision und HDR10+ lassen sich mit ffmpeg nicht erzeugen, das prüfen die Tests mit nachgebildeten Angaben.
#>
param(
    [string]$Ziel = (Join-Path $PSScriptRoot 'bibliothek'),
    [switch]$OhneArbeitsordner
)
$ErrorActionPreference = 'Stop'

$ffmpeg = (Get-Command ffmpeg.exe -ErrorAction SilentlyContinue).Source
if (-not $ffmpeg) {
    $pakete = Join-Path $env:LOCALAPPDATA 'Microsoft\WinGet\Packages'
    $ffmpeg = Get-ChildItem $pakete -Filter ffmpeg.exe -Recurse -ErrorAction SilentlyContinue | Select-Object -First 1 -ExpandProperty FullName
}
if (-not $ffmpeg) { throw 'ffmpeg.exe nicht gefunden.' }

if (Test-Path -LiteralPath $Ziel) {
    # Nur überschreiben, was dieses Skript selbst angelegt hat.
    if (-not (Test-Path -LiteralPath (Join-Path $Ziel 'testdaten.txt'))) { throw "Der Ordner $Ziel besteht schon und stammt nicht von diesem Skript." }
    Remove-Item -LiteralPath $Ziel -Recurse -Force
}
$D1 = Join-Path $Ziel 'D1'
$D2 = Join-Path $Ziel 'D2'
$bau = Join-Path ([IO.Path]::GetTempPath()) ('va_testdaten_' + [guid]::NewGuid().ToString('N'))
foreach ($o in $D1, $D2, $bau) { [void][IO.Directory]::CreateDirectory($o) }
Set-Content -LiteralPath (Join-Path $Ziel 'testdaten.txt') -Value 'Künstliche Testdaten, erzeugt von Erzeuge-Testdaten.ps1. Darf jederzeit gelöscht werden.' -Encoding UTF8

$srt = Join-Path $bau 'text.srt'
Set-Content -LiteralPath $srt -Encoding UTF8 -Value "1`r`n00:00:01,000 --> 00:00:04,000`r`nKünstlicher Untertitel`r`n`r`n2`r`n00:00:05,000 --> 00:00:08,000`r`nZweite Zeile`r`n"
$kap = Join-Path $bau 'kapitel.txt'
[IO.File]::WriteAllText($kap, ";FFMETADATA1`n[CHAPTER]`nTIMEBASE=1/1`nSTART=0`nEND=4`ntitle=Anfang`n[CHAPTER]`nTIMEBASE=1/1`nSTART=4`nEND=8`ntitle=Mitte`n[CHAPTER]`nTIMEBASE=1/1`nSTART=8`nEND=12`ntitle=Ende`n")
$schrift = Join-Path $bau 'Testschrift.ttf'
[IO.File]::WriteAllBytes($schrift, (New-Object byte[] 4096))

function Rufe([string[]]$Argumente, [string]$Datei) {
    [void][IO.Directory]::CreateDirectory([IO.Path]::GetDirectoryName($Datei))
    & $ffmpeg -hide_banner -v error -nostdin -y @Argumente $Datei
    if ($LASTEXITCODE -ne 0) { throw "ffmpeg gescheitert bei $Datei" }
}

# Nr. macht jedes Bild und damit jede Dateigröße einzigartig.
function Original([string]$Datei, [int]$Nr, [double]$Sek = 12, [string]$Groesse = '640x360', [string]$Rate = '24', [string]$Motiv = 'test',
                  [string[]]$Ton = @('deu'), [string]$TonCodec = 'ac3', [string[]]$Text = @(), [switch]$Kapitel, [string]$Titel = '',
                  [string]$Filter = '', [string[]]$Video = @('-c:v', 'libx264', '-preset', 'ultrafast', '-crf', '19', '-pix_fmt', 'yuv420p'), [string[]]$Extra = @()) {
    $bild = switch ($Motiv) {
        'mandel'  { "mandelbrot=s=${Groesse}:r=${Rate}:start_scale=$(3 - $Nr % 7 * 0.3)" -replace ',', '.' }
        'verlauf' { "gradients=s=${Groesse}:r=${Rate}:c0=0x05060c:c1=0x202a4a:c2=0x0a0a12:nb_colors=3:seed=${Nr}:speed=0.015" }
        default   { "testsrc2=s=${Groesse}:r=${Rate}" }
    }
    $bild += ",hue=h=$($Nr * 37 % 360),noise=alls=5:allf=t:all_seed=$Nr"
    if ($Filter) { $bild += ",$Filter" }
    $a = @('-f', 'lavfi', '-i', $bild)
    $n = 1
    foreach ($s in $Ton) { $a += @('-f', 'lavfi', '-i', "sine=f=$(180 + 60 * $n + $Nr):r=48000,aformat=channel_layouts=stereo"); $n++ }
    $tn = $n
    foreach ($s in $Text) { $a += @('-i', $srt); $n++ }
    if ($Kapitel) { $a += @('-i', $kap, '-map_chapters', "$n") }
    $a += @('-map', '0:v')
    for ($i = 1; $i -le $Ton.Count; $i++) { $a += @('-map', "${i}:a") }
    for ($i = 0; $i -lt $Text.Count; $i++) { $a += @('-map', "$($tn + $i):s") }
    $a += $Video + @('-c:a', $TonCodec)
    for ($i = 0; $i -lt $Ton.Count; $i++) { $a += @("-metadata:s:a:$i", "language=$($Ton[$i])", "-metadata:s:a:$i", "title=Ton $($Ton[$i])") }
    for ($i = 0; $i -lt $Text.Count; $i++) { $a += @("-metadata:s:s:$i", "language=$($Text[$i])") }
    if ($Text.Count) { $a += @('-c:s', $(if ($Datei -like '*.mp4') { 'mov_text' } else { 'srt' })) }
    if ($Titel) { $a += @('-metadata', "title=$Titel") }
    # -t statt einer Dauer je Quelle, damit Bild und Ton gleich lang sind.
    Rufe ($a + @('-t', ([string]$Sek -replace ',', '.')) + $Extra) $Datei
}

# Wie ein Ergebnis des Konverters, nur mit einem schnellen x265.
function Konvertierte([string]$Von, [string]$Datei, [int]$Crf = 27, [string[]]$Spuren = @('-map', '0', '-c', 'copy'), [hashtable]$Cv = @{}, [switch]$OhneCv,
                      [string[]]$Video = @('-pix_fmt', 'yuv420p10le'), [string]$X265 = '', [string[]]$Extra = @()) {
    $a = @('-i', $Von) + $Spuren + @('-c:v', 'libx265', '-preset', 'ultrafast', '-crf', "$Crf", '-x265-params', ('log-level=error' + $(if ($X265) { ":$X265" }))) + $Video
    if ([IO.Path]::GetExtension($Von) -eq '.mp4') { $a += @('-c:s', 'srt') }
    if (-not $OhneCv) {
        $tags = [ordered]@{
            CV_VERSION = '1'; CV_DATUM = '2026-11-02T18:30:00.0000000Z'; CV_QUALITAET = 'Transparent'; CV_ENCODER = 'nvenc_h265_10bit'
            CV_PRESET = 'slowest'; CV_WERT = '23'; CV_HANDBRAKE = '1.11.2'; CV_HDR = 'SDR'; CV_QUELLE = [IO.Path]::GetFileName($Von)
            CV_QUELLE_GROESSE = "$((Get-Item -LiteralPath $Von).Length)"; CV_RECHNER = 'TESTRECHNER'
        }
        foreach ($k in $Cv.Keys) { if ($null -eq $Cv[$k]) { $tags.Remove($k) } else { $tags[$k] = $Cv[$k] } }
        foreach ($k in $tags.Keys) { $a += @('-metadata', "$k=$($tags[$k])") }
    }
    Rufe ($a + $Extra) $Datei
}
function Kopiere([string]$Von, [string]$Nach) {
    [void][IO.Directory]::CreateDirectory([IO.Path]::GetDirectoryName($Nach))
    Copy-Item -LiteralPath $Von -Destination $Nach
}
function D1([string]$p) { Join-Path $D1 $p }
function D2([string]$p) { Join-Path $D2 $p }

$alles = @('-map', '0', '-c', 'copy')
$uhr = [Diagnostics.Stopwatch]::StartNew()

Write-Host 'Noch nicht konvertiert ...'
Original (D1 'Filme\Apfelmännchen (2024)\Apfelmännchen.mkv') 1 -Sek 20 -Groesse 1280x720 -Motiv mandel -Ton deu, eng -Text deu -Kapitel -Titel 'Apfelmännchen'
Kopiere  (D1 'Filme\Apfelmännchen (2024)\Apfelmännchen.mkv') (D2 'Filme\Apfelmännchen (2024)\Apfelmännchen.mkv')
Set-Content -LiteralPath (D1 'Filme\Apfelmännchen (2024)\Apfelmännchen.nfo') -Value 'Begleitdatei'
Original (D1 'Filme\Nachtfahrt (2023)\Nachtfahrt.mkv') 2 -Sek 16 -Groesse 1280x720 -Motiv verlauf
Kopiere  (D1 'Filme\Nachtfahrt (2023)\Nachtfahrt.mkv') (D2 'Filme\Nachtfahrt (2023)\Nachtfahrt.mkv')
foreach ($i in 1..3) {
    Original (D1 "Serien\Sternwarte\Staffel 1\Sternwarte S01E0$i.mkv") (10 + $i) -Sek 14 -Groesse 960x540
    Kopiere  (D1 "Serien\Sternwarte\Staffel 1\Sternwarte S01E0$i.mkv") (D2 "Serien\Sternwarte\Staffel 1\Sternwarte S01E0$i.mkv")
}
Original (D1 'Filme\Drama\Anderer Ordner (2018)\Anderer Ordner.mkv') 20
Kopiere  (D1 'Filme\Drama\Anderer Ordner (2018)\Anderer Ordner.mkv') (D2 'Filme\Anderer Ordner (2018)\Anderer Ordner.mkv')
Original (D1 'Filme\Schon sparsam (2020)\Schon sparsam.mp4') 21 -Video @('-c:v', 'libx264', '-preset', 'medium', '-crf', '38', '-pix_fmt', 'yuv420p')
Kopiere  (D1 'Filme\Schon sparsam (2020)\Schon sparsam.mp4') (D2 'Filme\Schon sparsam (2020)\Schon sparsam.mp4')
$hdrVideo = @('-c:v', 'libx265', '-preset', 'ultrafast', '-crf', '14')
$hdrFilter = 'format=yuv420p10le,setparams=color_primaries=bt2020:color_trc=smpte2084:colorspace=bt2020nc:range=tv'
$hdrParam = 'hdr10=1:repeat-headers=1:colorprim=bt2020:transfer=smpte2084:colormatrix=bt2020nc:master-display=G(13250,34500)B(7500,3000)R(34000,16000)WP(15635,16450)L(10000000,50):max-cll=1000,400'
Original (D1 'Filme\Polarlicht HDR (2025)\Polarlicht HDR.mkv') 22 -Sek 8 -Groesse 1280x720 -Motiv verlauf -Filter $hdrFilter -Video ($hdrVideo + @('-x265-params', "log-level=error:$hdrParam"))
Kopiere  (D1 'Filme\Polarlicht HDR (2025)\Polarlicht HDR.mkv') (D2 'Filme\Polarlicht HDR (2025)\Polarlicht HDR.mkv')

Write-Host 'Konvertiert, ohne Befund ...'
Original     (D2 'Filme\Alles gut (2017)\Alles gut.mkv') 30 -Ton deu, eng -Text deu, eng -Kapitel -Titel 'Alles gut'
Konvertierte (D2 'Filme\Alles gut (2017)\Alles gut.mkv') (D1 'Filme\Alles gut (2017)\Alles gut.mkv')
Original     (D2 'Filme\Neue Endung (2016)\Neue Endung.mp4') 31
Konvertierte (D2 'Filme\Neue Endung (2016)\Neue Endung.mp4') (D1 'Filme\Neue Endung (2016)\Neue Endung.mkv')
Original     (D2 'Filme\Umgezogen (2015)\Umgezogen.mkv') 32
Konvertierte (D2 'Filme\Umgezogen (2015)\Umgezogen.mkv') (D1 'Filme\Thriller\Umgezogen (2015)\Umgezogen.mkv')
Original     (D2 'Filme\Nachträglich (2012)\Nachträglich.mkv') 33
Konvertierte (D2 'Filme\Nachträglich (2012)\Nachträglich.mkv') (D1 'Filme\Nachträglich (2012)\Nachträglich.mkv') -OhneCv -Extra @('-metadata', 'CV_VERSION=1', '-metadata', 'CV_NACHTRAEGLICH=1', '-metadata', 'CV_DATUM=2026-11-02T18:30:00Z')
Original     (D1 'Filme\Auf D2 konvertiert (2014)\Auf D2 konvertiert.mkv') 34
Konvertierte (D1 'Filme\Auf D2 konvertiert (2014)\Auf D2 konvertiert.mkv') (D2 'Filme\Auf D2 konvertiert (2014)\Auf D2 konvertiert.mkv')
$t = Join-Path $bau 'gleich.mkv'
Original     $t 35
Konvertierte $t (D1 'Filme\Schon fertig (2011)\Schon fertig.mkv')
Kopiere      (D1 'Filme\Schon fertig (2011)\Schon fertig.mkv') (D2 'Filme\Schon fertig (2011)\Schon fertig.mkv')

Write-Host 'Konvertiert, mit Befund ...'
Original     (D2 'Befunde\Tonspur fehlt.mkv') 40 -Ton deu, eng
Konvertierte (D2 'Befunde\Tonspur fehlt.mkv') (D1 'Befunde\Tonspur fehlt.mkv') -Spuren @('-map', '0:v', '-map', '0:a:0', '-c', 'copy')
Original     (D2 'Befunde\Untertitel fehlt.mkv') 41 -Text deu, eng
Konvertierte (D2 'Befunde\Untertitel fehlt.mkv') (D1 'Befunde\Untertitel fehlt.mkv') -Spuren @('-map', '0:v', '-map', '0:a', '-map', '0:s:0', '-c', 'copy')
Original     (D2 'Befunde\Kapitel fehlen.mkv') 42 -Kapitel
Konvertierte (D2 'Befunde\Kapitel fehlen.mkv') (D1 'Befunde\Kapitel fehlen.mkv') -Extra @('-map_chapters', '-1')
Original     (D2 'Befunde\Andere Bildrate.mkv') 43
Konvertierte (D2 'Befunde\Andere Bildrate.mkv') (D1 'Befunde\Andere Bildrate.mkv') -Extra @('-r', '30')
Original     (D2 'Befunde\Andere Auflösung.mkv') 44
Konvertierte (D2 'Befunde\Andere Auflösung.mkv') (D1 'Befunde\Andere Auflösung.mkv') -Extra @('-vf', 'scale=480:270')
Original     (D2 'Befunde\Zu kurz.mkv') 45 -Sek 30
Konvertierte (D2 'Befunde\Zu kurz.mkv') (D1 'Befunde\Zu kurz.mkv') -Extra @('-t', '14')
Original     (D2 'Befunde\Ton umcodiert.mkv') 46 -TonCodec flac
Konvertierte (D2 'Befunde\Ton umcodiert.mkv') (D1 'Befunde\Ton umcodiert.mkv') -Spuren @('-map', '0', '-c', 'copy', '-c:a', 'ac3')
Original     (D2 'Befunde\Falsche Sprache.mkv') 47
Konvertierte (D2 'Befunde\Falsche Sprache.mkv') (D1 'Befunde\Falsche Sprache.mkv') -Extra @('-metadata:s:a:0', 'language=eng')
Original     (D2 'Befunde\Größer als vorher.mkv') 48 -Video @('-c:v', 'libx264', '-preset', 'medium', '-crf', '32', '-pix_fmt', 'yuv420p')
Konvertierte (D2 'Befunde\Größer als vorher.mkv') (D1 'Befunde\Größer als vorher.mkv') -Crf 8
Original     (D2 'Befunde\HDR verloren.mkv') 49 -Sek 6 -Motiv verlauf -Filter $hdrFilter -Video ($hdrVideo + @('-x265-params', "log-level=error:$hdrParam"))
Konvertierte (D2 'Befunde\HDR verloren.mkv') (D1 'Befunde\HDR verloren.mkv') -Video @('-pix_fmt', 'yuv420p') -Extra @('-vf', 'setparams=color_primaries=bt709:color_trc=bt709:colorspace=bt709', '-color_primaries', 'bt709', '-color_trc', 'bt709', '-colorspace', 'bt709')
Original     (D2 'Befunde\Laufzeit gemeldet.mkv') 50
Konvertierte (D2 'Befunde\Laufzeit gemeldet.mkv') (D1 'Befunde\Laufzeit gemeldet [pruefen].mkv')
Original     (D2 'Befunde\Ohne Markierung.mkv') 51
Konvertierte (D2 'Befunde\Ohne Markierung.mkv') (D1 'Befunde\Ohne Markierung [ungetaggt].mkv') -OhneCv
Original     (D2 'Befunde\Original geändert.mkv') 52
Konvertierte (D2 'Befunde\Original geändert.mkv') (D1 'Befunde\Original geändert.mkv') -Cv @{ CV_QUELLE_GROESSE = '123456789' }
Original     (D2 'Befunde\Halbbilder.mkv') 53 -Rate 25 -Filter 'setfield=tff' -Video @('-c:v', 'libx264', '-preset', 'ultrafast', '-crf', '19', '-pix_fmt', 'yuv420p', '-flags', '+ilme+ildct', '-x264opts', 'tff=1')
Konvertierte (D2 'Befunde\Halbbilder.mkv') (D1 'Befunde\Halbbilder.mkv')
Original     (D2 'Befunde\Schrift fehlt.mkv') 54 -Text deu -Extra @('-attach', $schrift, '-metadata:s:t:0', 'mimetype=application/x-truetype-font')
Konvertierte (D2 'Befunde\Schrift fehlt.mkv') (D1 'Befunde\Schrift fehlt.mkv') -Spuren @('-map', '0', '-map', '-0:t', '-c', 'copy')
Original     (D2 'Befunde\Sichtbar schlechter.mkv') 55 -Sek 20 -Groesse 1280x720 -Motiv mandel
Konvertierte (D2 'Befunde\Sichtbar schlechter.mkv') (D1 'Befunde\Sichtbar schlechter.mkv') -Crf 46 -Cv @{ CV_VMAF = '58.3'; CV_VMAF_MITTEL = '71.6' }

Write-Host 'Entscheidungen ...'
Original     (D2 'Filme\Vermutlich konvertiert (2010)\Vermutlich konvertiert.mkv') 60
Konvertierte (D2 'Filme\Vermutlich konvertiert (2010)\Vermutlich konvertiert.mkv') (D1 'Filme\Vermutlich konvertiert (2010)\Vermutlich konvertiert.mkv') -OhneCv
Original     (D1 'Filme\Langfassung (2009)\Langfassung.mkv') 61 -Sek 28
Original     (D2 'Filme\Langfassung (2009)\Langfassung.mkv') 62 -Sek 12
Original     $t 63
Konvertierte $t (D1 'Filme\Zweimal konvertiert (2008)\Zweimal konvertiert.mkv') -Crf 24 -Cv @{ CV_QUELLE = 'Zweimal konvertiert.mkv' }
Konvertierte $t (D2 'Filme\Zweimal konvertiert (2008)\Zweimal konvertiert.mkv') -Crf 30 -Cv @{ CV_QUELLE = 'Zweimal konvertiert.mkv' }
# Gleicher Name in verschiedenen Serien, auf D2 anders einsortiert: mehrdeutig.
Original (D1 'Serien\Leuchtturm\Folge 1.mkv') 64
Original (D1 'Serien\Hafen\Folge 1.mkv') 65
Original (D2 'Serien alt\Leuchtturm\Folge 1.mkv') 66
Original (D2 'Serien alt\Hafen\Folge 1.mkv') 67
# Ebenso, aber CV_QUELLE und die Größe lösen es auf.
Original     (D2 'Serien alt\Mole\Folge 2.mkv') 68
Original     (D2 'Serien alt\Kai\Folge 2.mkv') 69
Konvertierte (D2 'Serien alt\Mole\Folge 2.mkv') (D1 'Serien\Mole\Folge 2.mkv')
Konvertierte (D2 'Serien alt\Kai\Folge 2.mkv')  (D1 'Serien\Kai\Folge 2.mkv')
# Nur der Name passt, sonst nichts.
Original (D1 'Serien\Brandung\Pilot.mkv') 70 -Sek 20
Original (D2 'Serien alt\Gezeiten\Pilot.mkv') 71 -Sek 11

Write-Host 'Nur auf einer Seite ...'
Original     (D1 "Filme\Nur D1 (2007)\Nur D1 & [Sonder] Jo's.mkv") 80
Original     (D2 'Filme\Nur D2 (2006)\Nur D2.mkv') 81
Original     $t 82
Konvertierte $t (D1 'Filme\Nur D1 konvertiert (2005)\Nur D1 konvertiert.mkv') -Cv @{ CV_QUELLE = 'Nur D1 konvertiert.avi' }
[void][IO.Directory]::CreateDirectory((D1 'Filme\Defekt (2004)'))
$zufall = New-Object byte[] 200000; (New-Object Random 4).NextBytes($zufall)
[IO.File]::WriteAllBytes((D1 'Filme\Defekt (2004)\Defekt.mkv'), $zufall)

if (-not $OhneArbeitsordner) {
    Write-Host 'Arbeitsordner ...'
    Original     (D1 'Filme\Wartet auf dich (2022)\Wartet auf dich.mkv') 90
    Kopiere      (D1 'Filme\Wartet auf dich (2022)\Wartet auf dich.mkv') (D2 'Filme\Wartet auf dich (2022)\Wartet auf dich.mkv')
    Konvertierte (D1 'Filme\Wartet auf dich (2022)\Wartet auf dich.mkv') (D1 'ShrinkSync\Review\Filme\Wartet auf dich (2022)\Wartet auf dich.mkv')
    Original     (D1 'Temp\Zwischenablage.mkv') 91
    Original     (D1 'ActiveConverts\Gerade in Arbeit.mkv') 92
}

Remove-Item -LiteralPath $bau -Recurse -Force
$n = @(Get-ChildItem -LiteralPath $Ziel -Recurse -File)
Write-Host ("Fertig: {0} Dateien, {1:N0} MB in {2:N0} s" -f $n.Count, (($n | Measure-Object Length -Sum).Sum / 1MB), $uhr.Elapsed.TotalSeconds)
Write-Host "D1: $D1"
Write-Host "D2: $D2"
