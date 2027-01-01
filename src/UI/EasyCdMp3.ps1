Set-StrictMode -Version Latest
$ErrorActionPreference = 'Stop'

Add-Type -AssemblyName PresentationFramework, PresentationCore, WindowsBase, System.Windows.Forms

# スクリプト基準パス解決
$script:uiDir = Split-Path -Parent $MyInvocation.MyCommand.Path
$script:srcDir = Split-Path -Parent $script:uiDir
$script:appRoot = Split-Path -Parent $script:srcDir
$script:coreDir = Join-Path $script:srcDir 'Core'
$script:winDir = Join-Path $script:srcDir 'Windows'
$script:xamlPath = Join-Path $script:uiDir 'MainWindow.xaml'

# 直下 *.cs 限定・/codepage:65001 二重防御単一コンパイル（再ロード防止ガード付き）
if (-not ([System.Management.Automation.PSTypeName]'EasyCdMp3.Core.ErrorCatalog').Type) {
    $coreFiles = Get-ChildItem -LiteralPath $script:coreDir -File -Filter '*.cs' | Sort-Object Name | ForEach-Object { $_.FullName }
    $winFiles = Get-ChildItem -LiteralPath $script:winDir -File -Filter '*.cs' | Sort-Object Name | ForEach-Object { $_.FullName }
    $csFiles = @($coreFiles) + @($winFiles)

    if ($csFiles.Count -eq 0) {
        [System.Windows.MessageBox]::Show(
            'アプリの構成ファイル（*.cs）が見つかりませんでした。ZIP ファイルをすべて展開した状態で起動してください。',
            'EasyCdMp3 起動エラー',
            [System.Windows.MessageBoxButton]::OK,
            [System.Windows.MessageBoxImage]::Error
        ) | Out-Null
        exit 1
    }

    $compilerParams = New-Object System.CodeDom.Compiler.CompilerParameters
    $compilerParams.GenerateInMemory = $true
    $compilerParams.CompilerOptions = '/codepage:65001'
    $null = $compilerParams.ReferencedAssemblies.Add('System.dll')
    $null = $compilerParams.ReferencedAssemblies.Add('System.Core.dll')
    $null = $compilerParams.ReferencedAssemblies.Add('System.Xml.dll')
    $null = $compilerParams.ReferencedAssemblies.Add('System.Net.dll')

    Add-Type -Path $csFiles -CompilerParameters $compilerParams
}

# ログ・設定初期化
$script:defaultMusicDir = [Environment]::GetFolderPath([Environment+SpecialFolder]::MyMusic)
if ([string]::IsNullOrWhiteSpace($script:defaultMusicDir)) {
    $script:defaultMusicDir = [Environment]::GetFolderPath([Environment+SpecialFolder]::UserProfile)
}
$script:localAppDataDir = [Environment]::GetFolderPath([Environment+SpecialFolder]::LocalApplicationData)
$script:fallbackAppDir = Join-Path $script:localAppDataDir 'EasyCdMp3'
$script:logDir = Join-Path $script:appRoot 'logs'
$script:logger = New-Object EasyCdMp3.Core.DiagnosticLogger($script:logDir)
$script:settingsStore = New-Object EasyCdMp3.Core.SettingsStore($script:appRoot, $script:defaultMusicDir, $script:logger)

# アプリケーションディレクトリが書込不可ならログ先も %LOCALAPPDATA% へフォールバック
$script:usedSettingsFallback = $false
$resolvedStoreDir = $script:settingsStore.ResolveStorageDirectory([ref]$script:usedSettingsFallback)
if ($script:usedSettingsFallback -and -not [string]::IsNullOrWhiteSpace($resolvedStoreDir)) {
    $script:logDir = Join-Path $resolvedStoreDir 'logs'
    $script:logger = New-Object EasyCdMp3.Core.DiagnosticLogger($script:logDir)
    $script:settingsStore = New-Object EasyCdMp3.Core.SettingsStore($script:appRoot, $script:defaultMusicDir, $script:logger)
}

function Append-TechDetail {
    param([string]$Message)
    if ([string]::IsNullOrWhiteSpace($Message)) { return }
    if ($null -ne $script:txtTechnicalDetail) {
        $ts = (Get-Date).ToString('HH:mm:ss')
        $line = "[$ts] $Message`r`n"
        $script:txtTechnicalDetail.AppendText($line)
        $script:txtTechnicalDetail.ScrollToEnd()
    }
}

# XAML ロード（UTF-8 StreamReader + XmlReader）
if (-not (Test-Path -LiteralPath $script:xamlPath)) {
    [System.Windows.MessageBox]::Show(
        '画面定義ファイル（MainWindow.xaml）が見つかりませんでした。ZIP ファイルをすべて展開した状態で起動してください。',
        'EasyCdMp3 起動エラー',
        [System.Windows.MessageBoxButton]::OK,
        [System.Windows.MessageBoxImage]::Error
    ) | Out-Null
    exit 1
}

$streamReader = $null
$xmlReader = $null
try {
    $streamReader = New-Object System.IO.StreamReader($script:xamlPath, [System.Text.Encoding]::UTF8, $false)
    $xmlReader = [System.Xml.XmlReader]::Create($streamReader)
    $script:window = [System.Windows.Markup.XamlReader]::Load($xmlReader)
}
finally {
    if ($null -ne $xmlReader) { $xmlReader.Dispose() }
    if ($null -ne $streamReader) { $streamReader.Dispose() }
}

# コントロール接続
$script:mainTabControl = $script:window.FindName('MainTabControl')
$script:cmbDrives = $script:window.FindName('CmbDrives')
$script:btnReloadDrive = $script:window.FindName('BtnReloadDrive')
$script:btnEjectDrive = $script:window.FindName('BtnEjectDrive')
$script:btnLoadVirtualCd = $script:window.FindName('BtnLoadVirtualCd')
$script:txtAlbumTitle = $script:window.FindName('TxtAlbumTitle')
$script:txtAlbumYear = $script:window.FindName('TxtAlbumYear')
$script:txtAlbumArtist = $script:window.FindName('TxtAlbumArtist')
$script:txtLookupQuery = $script:window.FindName('TxtLookupQuery')
$script:btnLookupDiscId = $script:window.FindName('BtnLookupDiscId')
$script:btnLookupKeyword = $script:window.FindName('BtnLookupKeyword')
$script:txtNoCoverHint = $script:window.FindName('TxtNoCoverHint')
$script:imgCoverPreview = $script:window.FindName('ImgCoverPreview')
$script:btnSelectCover = $script:window.FindName('BtnSelectCover')
$script:btnSelectAllTracks = $script:window.FindName('BtnSelectAllTracks')
$script:btnUnselectAllTracks = $script:window.FindName('BtnUnselectAllTracks')
$script:txtTrackSummary = $script:window.FindName('TxtTrackSummary')
$script:listTracks = $script:window.FindName('ListTracks')
$script:cmbRipQuality = $script:window.FindName('CmbRipQuality')
$script:txtRipOutputDir = $script:window.FindName('TxtRipOutputDir')
$script:btnBrowseRipOutputDir = $script:window.FindName('BtnBrowseRipOutputDir')
$script:btnStartRip = $script:window.FindName('BtnStartRip')

$script:dropZoneBorder = $script:window.FindName('DropZoneBorder')
$script:btnAddFiles = $script:window.FindName('BtnAddFiles')
$script:btnAddFolder = $script:window.FindName('BtnAddFolder')
$script:btnRemoveSelectedFile = $script:window.FindName('BtnRemoveSelectedFile')
$script:btnClearFiles = $script:window.FindName('BtnClearFiles')
$script:listConvertItems = $script:window.FindName('ListConvertItems')
$script:cmbConvertQuality = $script:window.FindName('CmbConvertQuality')
$script:radOutputSameFolder = $script:window.FindName('RadOutputSameFolder')
$script:radOutputCustomFolder = $script:window.FindName('RadOutputCustomFolder')
$script:txtConvertOutputDir = $script:window.FindName('TxtConvertOutputDir')
$script:btnBrowseConvertOutputDir = $script:window.FindName('BtnBrowseConvertOutputDir')
$script:btnStartConvert = $script:window.FindName('BtnStartConvert')

$script:txtStatus = $script:window.FindName('TxtStatus')
$script:txtProgressPercent = $script:window.FindName('TxtProgressPercent')
$script:progressMain = $script:window.FindName('ProgressMain')
$script:btnCancel = $script:window.FindName('BtnCancel')
$script:btnOpenOutputFolder = $script:window.FindName('BtnOpenOutputFolder')
$script:txtTechnicalDetail = $script:window.FindName('TxtTechnicalDetail')

# 状態変数（UI スレッド専用）
$script:currentDrives = New-Object 'System.Collections.ObjectModel.ObservableCollection[object]'
$script:trackViewItems = New-Object 'System.Collections.ObjectModel.ObservableCollection[object]'
$script:convertViewItems = New-Object 'System.Collections.ObjectModel.ObservableCollection[object]'
$script:currentToc = $null
$script:currentDriveLetter = ''
$script:isVirtualCdActive = $false
$script:coverImageBytes = $null
$script:coverMimeType = $null
$script:lastOutputDirectory = $script:defaultMusicDir

$script:cmbDrives.ItemsSource = $script:currentDrives
$script:cmbDrives.DisplayMemberPath = 'DisplayName'
$script:listTracks.ItemsSource = $script:trackViewItems
$script:listConvertItems.ItemsSource = $script:convertViewItems

# バックグラウンドジョブ管理＆非同期 Closing 状態変数（DCH-015）
$script:activeBridge = $null
$script:activeRunspace = $null
$script:activePowerShell = $null
$script:activeAsyncHandle = $null
$script:activeJobKind = ''
$script:activeJobCanCancel = $false
$script:isClosingPending = $false
$script:forceClosing = $false
$script:isConfirmDialogOpen = $false
$script:closingStopwatch = $null

function Get-SelectedBitrate {
    param([System.Windows.Controls.ComboBox]$ComboBox)
    $selected = $ComboBox.SelectedItem
    if ($null -ne $selected -and $null -ne $selected.Tag) {
        $val = 0
        if ([int]::TryParse([string]$selected.Tag, [ref]$val)) {
            if ([EasyCdMp3.Core.QualityPresets]::IsValidBitrate($val)) {
                return $val
            }
        }
    }
    return 192
}

function Set-SelectedBitrate {
    param(
        [System.Windows.Controls.ComboBox]$ComboBox,
        [int]$BitrateKbps
    )
    foreach ($item in $ComboBox.Items) {
        if ([string]$item.Tag -eq [string]$BitrateKbps) {
            $ComboBox.SelectedItem = $item
            return
        }
    }
    $ComboBox.SelectedIndex = 0
}

function Format-Duration {
    param([double]$Seconds)
    if ($Seconds -lt 0) { $Seconds = 0 }
    $totalSec = [int][Math]::Round($Seconds)
    $min = [int][Math]::Floor($totalSec / 60)
    $sec = $totalSec % 60
    return ('{0:D2}:{1:D2}' -f $min, $sec)
}

function Format-FileSize {
    param([long]$Bytes)
    if ($Bytes -ge 1048576) {
        return ('{0:F1} MB' -f ($Bytes / 1048576.0))
    }
    if ($Bytes -ge 1024) {
        return ('{0:F0} KB' -f ($Bytes / 1024.0))
    }
    return ("$Bytes B")
}

function Update-TrackSummary {
    $selectedCount = 0
    foreach ($item in $script:trackViewItems) {
        if ($item.IsSelected) { $selectedCount++ }
    }
    $script:txtTrackSummary.Text = "  $selectedCount 曲選択中（全 $($script:trackViewItems.Count) 曲）"
}

function Set-CoverPreviewBytes {
    param(
        [byte[]]$ImageBytes,
        [string]$MimeType
    )
    if ($null -eq $ImageBytes -or $ImageBytes.Length -eq 0) {
        $script:coverImageBytes = $null
        $script:coverMimeType = $null
        $script:imgCoverPreview.Source = $null
        $script:txtNoCoverHint.Visibility = [System.Windows.Visibility]::Visible
        return
    }

    $validation = [EasyCdMp3.Core.ImageValidator]::Validate($ImageBytes, $MimeType)
    if (-not $validation.IsValid) {
        Append-TechDetail ("Cover rejected: " + $validation.Reason)
        [System.Windows.MessageBox]::Show(
            [EasyCdMp3.Core.ErrorCatalog]::FormatUserMessage([EasyCdMp3.Core.AppErrorCode]::InvalidCoverImage),
            'ジャケット画像エラー',
            [System.Windows.MessageBoxButton]::OK,
            [System.Windows.MessageBoxImage]::Warning
        ) | Out-Null
        return
    }

    $ms = $null
    try {
        $ms = New-Object System.IO.MemoryStream($ImageBytes, $false)
        $bmp = New-Object System.Windows.Media.Imaging.BitmapImage
        $bmp.BeginInit()
        $bmp.DecodePixelWidth = 300
        $bmp.CacheOption = [System.Windows.Media.Imaging.BitmapCacheOption]::OnLoad
        $bmp.StreamSource = $ms
        $bmp.EndInit()
        $bmp.Freeze()
        $script:imgCoverPreview.Source = $bmp
        $script:txtNoCoverHint.Visibility = [System.Windows.Visibility]::Collapsed
        $script:coverImageBytes = $ImageBytes
        $script:coverMimeType = $validation.MimeType
    }
    catch {
        Append-TechDetail ("BitmapImage load failed: " + $_.Exception.GetType().Name)
    }
    finally {
        if ($null -ne $ms) { $ms.Dispose() }
    }
}

function Save-AppSettingsSafe {
    try {
        $s = New-Object EasyCdMp3.Core.AppSettings
        $s.SchemaVersion = [EasyCdMp3.Core.AppSettings]::CurrentSchemaVersion
        $s.OutputDirectory = $script:txtRipOutputDir.Text
        if ($script:radOutputCustomFolder.IsChecked) {
            $s.ConvertOutputMode = [EasyCdMp3.Core.ConvertOutputMode]::CustomDirectory
        } else {
            $s.ConvertOutputMode = [EasyCdMp3.Core.ConvertOutputMode]::SameAsSource
        }
        $s.ConvertOutputDirectory = $script:txtConvertOutputDir.Text
        $qualityCombo = if ($script:mainTabControl.SelectedIndex -eq 1) { $script:cmbConvertQuality } else { $script:cmbRipQuality }
        $s.DefaultBitrateKbps = Get-SelectedBitrate -ComboBox $qualityCombo
        $s.DefaultChannels = 2
        $script:settingsStore.Save($s)
    }
    catch {
        Append-TechDetail ("Settings save skipped: " + $_.Exception.GetType().Name)
    }
}

function Open-SafeOutputFolder {
    param([string]$TargetPath)
    if ([string]::IsNullOrWhiteSpace($TargetPath)) {
        [System.Windows.MessageBox]::Show(
            '開くフォルダがまだ決まっていません。',
            '保存フォルダを開く',
            [System.Windows.MessageBoxButton]::OK,
            [System.Windows.MessageBoxImage]::Information
        ) | Out-Null
        return
    }

    if ($TargetPath.StartsWith('\\')) {
        [System.Windows.MessageBox]::Show(
            "ネットワークフォルダは自動オープン非対応です。エクスプローラーで次のパスを開いてください：`r`n$TargetPath",
            '保存フォルダを開く',
            [System.Windows.MessageBoxButton]::OK,
            [System.Windows.MessageBoxImage]::Information
        ) | Out-Null
        return
    }

    if ($TargetPath.Contains('"') -or $TargetPath.Contains("`r") -or $TargetPath.Contains("`n")) {
        Append-TechDetail 'Rejected unsafe characters in explorer target path.'
        return
    }

    $fullPath = ''
    try {
        $fullPath = [System.IO.Path]::GetFullPath($TargetPath)
    }
    catch {
        [System.Windows.MessageBox]::Show(
            '指定されたフォルダのパスが正しくありません。',
            '保存フォルダを開く',
            [System.Windows.MessageBoxButton]::OK,
            [System.Windows.MessageBoxImage]::Warning
        ) | Out-Null
        return
    }

    if ($fullPath -notmatch '^[A-Za-z]:\\') {
        [System.Windows.MessageBox]::Show(
            "ネットワークフォルダまたは特殊パスは自動オープン非対応です。エクスプローラーで次のパスを開いてください：`r`n$fullPath",
            '保存フォルダを開く',
            [System.Windows.MessageBoxButton]::OK,
            [System.Windows.MessageBoxImage]::Information
        ) | Out-Null
        return
    }

    if (-not [System.IO.Directory]::Exists($fullPath)) {
        [System.Windows.MessageBox]::Show(
            "保存先フォルダが見つかりませんでした。`r`n$fullPath",
            '保存フォルダを開く',
            [System.Windows.MessageBoxButton]::OK,
            [System.Windows.MessageBoxImage]::Warning
        ) | Out-Null
        return
    }

    $winDir = [Environment]::GetFolderPath([Environment+SpecialFolder]::Windows)
    $explorerExe = [System.IO.Path]::Combine($winDir, 'explorer.exe')
    if (-not [System.IO.File]::Exists($explorerExe)) {
        Append-TechDetail 'explorer.exe was not found under Windows directory.'
        return
    }

    # CommandLineToArgvW 末尾バックスラッシュ破損防止：ドライブルート以外は TrimEnd('\') して引用符囲み
    $argPath = ''
    if ($fullPath -match '^[A-Za-z]:\\$') {
        $argPath = $fullPath
    } else {
        $trimmed = $fullPath.TrimEnd('\')
        $argPath = '"' + $trimmed + '"'
    }

    try {
        $psi = New-Object System.Diagnostics.ProcessStartInfo
        $psi.FileName = $explorerExe
        $psi.Arguments = $argPath
        $psi.UseShellExecute = $false
        $null = [System.Diagnostics.Process]::Start($psi)
    }
    catch {
        Append-TechDetail ("explorer launch failed: " + $_.Exception.GetType().Name)
    }
}

function Set-JobControlsEnabled {
    param(
        [bool]$IsRunning,
        [bool]$CanCancel
    )
    $idle = (-not $IsRunning)
    # 実行中は取り出し・再読み込みも含めて操作系をすべて無効化
    $script:btnStartRip.IsEnabled = $idle
    $script:btnStartConvert.IsEnabled = $idle
    $script:btnLookupDiscId.IsEnabled = $idle
    $script:btnLookupKeyword.IsEnabled = $idle
    $script:btnLoadVirtualCd.IsEnabled = $idle
    $script:btnEjectDrive.IsEnabled = $idle
    $script:btnReloadDrive.IsEnabled = $idle
    $script:cmbDrives.IsEnabled = $idle
    $script:btnSelectCover.IsEnabled = $idle
    $script:btnSelectAllTracks.IsEnabled = $idle
    $script:btnUnselectAllTracks.IsEnabled = $idle
    $script:btnBrowseRipOutputDir.IsEnabled = $idle
    $script:btnBrowseConvertOutputDir.IsEnabled = $idle
    $script:btnAddFiles.IsEnabled = $idle
    $script:btnAddFolder.IsEnabled = $idle
    $script:btnRemoveSelectedFile.IsEnabled = $idle
    $script:btnClearFiles.IsEnabled = $idle
    $script:btnCancel.IsEnabled = ($IsRunning -and $CanCancel)
}

function Set-AllControlsDisabledForClosing {
    Set-JobControlsEnabled -IsRunning $true -CanCancel $false
    $script:btnOpenOutputFolder.IsEnabled = $false
}

function Start-BackgroundJob {
    param(
        [string]$JobKind,
        [bool]$CanCancel,
        [scriptblock]$WorkerScript,
        [hashtable]$Parameters
    )
    if ($null -ne $script:activeBridge) {
        return $false
    }

    $bridge = New-Object EasyCdMp3.Windows.JobRunnerBridge
    $runspace = [System.Management.Automation.Runspaces.RunspaceFactory]::CreateRunspace()
    $runspace.ApartmentState = [System.Threading.ApartmentState]::MTA
    $runspace.ThreadOptions = [System.Management.Automation.Runspaces.PSThreadOptions]::ReuseThread
    $runspace.Open()

    $ps = [System.Management.Automation.PowerShell]::Create()
    $ps.Runspace = $runspace
    $null = $ps.AddScript($WorkerScript)
    $null = $ps.AddParameter('Bridge', $bridge)
    foreach ($key in $Parameters.Keys) {
        $null = $ps.AddParameter($key, $Parameters[$key])
    }

    $script:activeBridge = $bridge
    $script:activeRunspace = $runspace
    $script:activePowerShell = $ps
    $script:activeJobKind = $JobKind
    $script:activeJobCanCancel = $CanCancel
    $script:progressMain.Value = 0
    $script:txtProgressPercent.Text = ''

    Set-JobControlsEnabled -IsRunning $true -CanCancel $CanCancel
    $bridge.MarkStarted()
    $script:activeAsyncHandle = $ps.BeginInvoke()
    $script:timer.Start()
    return $true
}

function Complete-ActiveJobCleanup {
    $ps = $script:activePowerShell
    $rs = $script:activeRunspace
    $handle = $script:activeAsyncHandle
    $bridge = $script:activeBridge

    $script:activePowerShell = $null
    $script:activeRunspace = $null
    $script:activeAsyncHandle = $null
    $script:activeBridge = $null

    try {
        if ($null -ne $ps -and $null -ne $handle) {
            try { $null = $ps.EndInvoke($handle) } catch { Append-TechDetail ("EndInvoke exception: " + $_.Exception.GetType().Name) }
        }
    }
    finally {
        if ($null -ne $ps) {
            try { $ps.Dispose() } catch {}
        }
        if ($null -ne $rs) {
            try { $rs.Close() } catch {}
            try { $rs.Dispose() } catch {}
        }
        if ($null -ne $bridge) {
            try { $bridge.Dispose() } catch {}
        }
    }
}

function Apply-TocToUi {
    param(
        [EasyCdMp3.Core.CdToc]$Toc,
        [string]$DriveLetter,
        [bool]$IsVirtual
    )
    $script:currentToc = $Toc
    $script:currentDriveLetter = $DriveLetter
    $script:isVirtualCdActive = $IsVirtual
    $script:trackViewItems.Clear()

    foreach ($tr in $Toc.AudioTracks) {
        $row = [PSCustomObject]@{
            TrackNumber = $tr.TrackNumber
            StartLba = $tr.StartLba
            EndLbaExclusive = $tr.EndLbaExclusive
            SectorCount = $tr.SectorCount
            DurationSeconds = $tr.DurationSeconds
            DurationText = Format-Duration -Seconds $tr.DurationSeconds
            Control = $tr.Control
            IsAudio = $tr.IsAudio
            IsSelected = $true
            Title = $tr.Title
            Artist = $tr.Artist
        }
        $script:trackViewItems.Add($row)
    }

    Update-TrackSummary
    if ($IsVirtual) {
        $script:txtAlbumTitle.Text = 'テスト用仮想アルバム'
        $script:txtAlbumArtist.Text = 'EasyCdMp3 テスト'
        $script:txtStatus.Text = "テスト用仮想 CD を読み込みました（$($Toc.AudioTracks.Count) 曲・各 5 秒）。「MP3で取り込む」で体験できます。"
    } else {
        $script:txtStatus.Text = "CD を読み込みました（オーディオ $($Toc.AudioTracks.Count) 曲）。"
        if ($Toc.HasAmbiguousSessionBoundary) {
            Append-TechDetail 'Standard TOC fallback detected audio-to-data boundary; no speculative subtraction applied.'
        }
    }
    Append-TechDetail ("DiscId: " + $Toc.DiscId + " (MultiSession=" + $Toc.IsMultiSession + ", FallbackStdToc=" + $Toc.UsedFallbackStandardToc + ")")
}

function Handle-JobCompleted {
    param(
        [string]$JobKind,
        [object]$Bridge
    )
    if ($Bridge.IsFaulted) {
        $script:txtStatus.Text = $Bridge.ErrorMessage
        Append-TechDetail ("Job[$JobKind] fault: " + $Bridge.ErrorCode + " " + $Bridge.TechnicalDetail)
        return
    }
    if ($Bridge.IsCancelled) {
        $script:txtStatus.Text = $Bridge.ErrorMessage
        return
    }

    $res = $Bridge.Result
    switch ($JobKind) {
        'enumerate-drives' {
            $script:currentDrives.Clear()
            if ($null -ne $res) {
                foreach ($d in $res) {
                    $script:currentDrives.Add($d)
                }
            }
            if ($script:currentDrives.Count -gt 0) {
                $script:cmbDrives.SelectedIndex = 0
                $script:txtStatus.Text = "CD ドライブを $($script:currentDrives.Count) 台見つけました。"
            } else {
                $script:txtStatus.Text = '物理 CD ドライブが見つかりませんでした。「テスト用仮想CDを読み込む」でもお試しいただけます。'
            }
        }
        'read-toc' {
            if ($null -ne $res) {
                Apply-TocToUi -Toc $res.Toc -DriveLetter $res.DriveLetter -IsVirtual $res.IsVirtual
            }
        }
        'eject-drive' {
            $script:currentToc = $null
            $script:trackViewItems.Clear()
            Update-TrackSummary
            $script:txtStatus.Text = 'CD トレイを取り出しました。'
        }
        'expand-inputs' {
            if ($null -ne $res) {
                $existing = New-Object 'System.Collections.Generic.HashSet[string]' ([System.StringComparer]::OrdinalIgnoreCase)
                foreach ($cur in $script:convertViewItems) {
                    $null = $existing.Add($cur.SourcePath)
                }
                $added = 0
                foreach ($item in $res.Items) {
                    if ($existing.Add($item.SourcePath)) {
                        $row = [PSCustomObject]@{
                            Id = $item.Id
                            SourcePath = $item.SourcePath
                            FileName = [System.IO.Path]::GetFileName($item.SourcePath)
                            Extension = $item.Extension
                            FileSizeBytes = $item.FileSizeBytes
                            SizeText = Format-FileSize -Bytes $item.FileSizeBytes
                            StatusText = '待機中'
                            Message = ''
                        }
                        $script:convertViewItems.Add($row)
                        $added++
                    }
                }
                foreach ($w in $res.Warnings) {
                    Append-TechDetail ("Expand warning: " + $w)
                }
                $script:txtStatus.Text = "$added 件の音楽ファイルを変換リストに追加しました（合計 $($script:convertViewItems.Count) 件）。"
            }
        }
        'lookup-discid' {
            Apply-LookupResult -LookupResult $res
        }
        'lookup-keyword' {
            Apply-LookupResult -LookupResult $res
        }
        'rip' {
            if ($null -ne $res) {
                $script:txtStatus.Text = $res.UserMessage
                if (-not [string]::IsNullOrWhiteSpace($res.OutputDirectory)) {
                    $script:lastOutputDirectory = $res.OutputDirectory
                }
                $script:progressMain.Value = 100
                $script:txtProgressPercent.Text = '100%'
                if ($res.Warnings.Count -gt 0) {
                    foreach ($w in $res.Warnings) { Append-TechDetail ("Rip warning: " + $w) }
                }
                if ($res.Status -eq [EasyCdMp3.Core.JobCompletionStatus]::Failed) {
                    Append-TechDetail ("Rip failed: " + $res.ErrorCode)
                }
            }
        }
        'convert' {
            if ($null -ne $res) {
                $script:txtStatus.Text = $res.UserMessage
                $script:progressMain.Value = 100
                $script:txtProgressPercent.Text = '100%'
                $statusByPath = @{}
                foreach ($r in $res.Results) {
                    $statusByPath[$r.SourcePath] = $r
                }
                foreach ($row in $script:convertViewItems) {
                    if ($statusByPath.ContainsKey($row.SourcePath)) {
                        $rr = $statusByPath[$row.SourcePath]
                        switch ($rr.Status) {
                            ([EasyCdMp3.Core.ConversionItemStatus]::Succeeded) {
                                $row.StatusText = '完了'
                                $row.Message = [System.IO.Path]::GetFileName($rr.OutputPath)
                                if (-not [string]::IsNullOrWhiteSpace($rr.OutputPath)) {
                                    $script:lastOutputDirectory = [System.IO.Path]::GetDirectoryName($rr.OutputPath)
                                }
                            }
                            ([EasyCdMp3.Core.ConversionItemStatus]::Failed) {
                                $row.StatusText = 'エラー'
                                $row.Message = ($rr.UserMessage -replace "`r|`n", ' ')
                            }
                            ([EasyCdMp3.Core.ConversionItemStatus]::Cancelled) {
                                $row.StatusText = '中止'
                                $row.Message = '中止されました'
                            }
                        }
                    }
                }
                $script:listConvertItems.Items.Refresh()
            }
        }
    }
}

function Apply-LookupResult {
    param([EasyCdMp3.Core.AlbumLookupResult]$LookupResult)
    if ($null -eq $LookupResult) { return }
    if (-not $LookupResult.Success -or $LookupResult.Candidates.Count -eq 0) {
        $script:txtStatus.Text = ($LookupResult.UserMessage -replace "`r|`n", ' ')
        Append-TechDetail ("Lookup failed: " + $LookupResult.ErrorCode + " " + $LookupResult.Detail)
        return
    }

    $cand = $LookupResult.Candidates[0]
    if (-not [string]::IsNullOrWhiteSpace($cand.Title)) { $script:txtAlbumTitle.Text = $cand.Title }
    if (-not [string]::IsNullOrWhiteSpace($cand.Artist)) { $script:txtAlbumArtist.Text = $cand.Artist }
    if ($cand.Year.HasValue) { $script:txtAlbumYear.Text = [string]$cand.Year.Value }
    if ($null -ne $cand.CoverImageBytes -and $cand.CoverImageBytes.Length -gt 0) {
        Set-CoverPreviewBytes -ImageBytes $cand.CoverImageBytes -MimeType $cand.CoverMimeType
    }

    if ($cand.Tracks.Count -gt 0) {
        foreach ($row in $script:trackViewItems) {
            foreach ($meta in $cand.Tracks) {
                if ($meta.TrackNumber.HasValue -and $meta.TrackNumber.Value -eq $row.TrackNumber) {
                    if (-not [string]::IsNullOrWhiteSpace($meta.Title)) { $row.Title = $meta.Title }
                    if (-not [string]::IsNullOrWhiteSpace($meta.Artist)) { $row.Artist = $meta.Artist }
                    break
                }
            }
        }
        $script:listTracks.Items.Refresh()
    }
    $script:txtStatus.Text = "曲情報を取得しました（$($cand.Source): $($cand.Title)）。"
}

# DispatcherTimer（100ms・1 tick 最大 100 件ドレイン・非同期 Closing 確認ガード）
$script:timer = New-Object System.Windows.Threading.DispatcherTimer
$script:timer.Interval = [TimeSpan]::FromMilliseconds(100)
$script:timer.Add_Tick({
    if ($script:isConfirmDialogOpen) {
        return
    }

    if ($null -eq $script:activeBridge) {
        $script:timer.Stop()
        return
    }

    # 1 tick 最大 100 件ドレイン
    $drained = 0
    $ev = $null
    while ($drained -lt 100 -and $script:activeBridge.TryDequeueEvent([ref]$ev)) {
        $drained++
        if ($null -ne $ev) {
            if ($ev.Kind -eq [EasyCdMp3.Core.JobProgressKind]::Progress -or $ev.Kind -eq [EasyCdMp3.Core.JobProgressKind]::ItemCompleted) {
                $script:progressMain.Value = $ev.OverallPercent
                $script:txtProgressPercent.Text = "$($ev.OverallPercent)%"
            }
            if (-not [string]::IsNullOrWhiteSpace($ev.StatusText)) {
                $script:txtStatus.Text = $ev.StatusText
            }
            if ($ev.Kind -eq [EasyCdMp3.Core.JobProgressKind]::Warning -or $ev.Kind -eq [EasyCdMp3.Core.JobProgressKind]::ItemFailed) {
                Append-TechDetail ($ev.Kind.ToString() + ': ' + $ev.StatusText + ' ' + $ev.Detail)
            }
        }
    }

    if ($script:activeBridge.IsFinished) {
        $completedBridge = $script:activeBridge
        $completedKind = $script:activeJobKind

        if ($script:isClosingPending) {
            # Close() 呼び出し直前に必ず timer.Stop() を実行
            $script:timer.Stop()
            try {
                Complete-ActiveJobCleanup
            }
            finally {
                $script:activeBridge = $null
                $script:isClosingPending = $false
            }
            Save-AppSettingsSafe
            $script:window.Close()
            return
        }

        $script:timer.Stop()
        Complete-ActiveJobCleanup
        Handle-JobCompleted -JobKind $completedKind -Bridge $completedBridge
        Set-JobControlsEnabled -IsRunning $false -CanCancel $false
        return
    }

    # 非同期終了保留 10 秒超過時の確認ダイアログ（DCH-015）
    if ($script:isClosingPending -and $null -ne $script:closingStopwatch -and $script:closingStopwatch.ElapsedMilliseconds -ge 10000) {
        $script:isConfirmDialogOpen = $true
        $script:timer.Stop()
        $userChoseForce = $false
        try {
            $answer = [System.Windows.MessageBox]::Show(
                "処理の中止・後片付けに時間がかかっています。`r`nこのまま強制終了しますか？（通常は「いいえ」を選んでお待ちください）",
                '終了確認',
                [System.Windows.MessageBoxButton]::YesNo,
                [System.Windows.MessageBoxImage]::Question,
                [System.Windows.MessageBoxResult]::No
            )
            if ($answer -eq [System.Windows.MessageBoxResult]::Yes) {
                $userChoseForce = $true
            }
        }
        catch {
            Append-TechDetail ("Confirm dialog exception: " + $_.Exception.GetType().Name)
            $userChoseForce = $false
        }
        finally {
            $script:isConfirmDialogOpen = $false
        }

        # ダイアログ復帰直後に IsFinished を再確認
        if ($null -eq $script:activeBridge -or $script:activeBridge.IsFinished) {
            $script:timer.Stop()
            try {
                Complete-ActiveJobCleanup
            }
            finally {
                $script:activeBridge = $null
                $script:isClosingPending = $false
            }
            Save-AppSettingsSafe
            $script:window.Close()
            return
        }

        if ($userChoseForce) {
            $script:forceClosing = $true
            $script:timer.Stop()
            try {
                if ($null -ne $script:activePowerShell) {
                    $null = $script:activePowerShell.BeginStop($null, $null)
                }
            }
            catch {
                Append-TechDetail ("BeginStop failed: " + $_.Exception.GetType().Name)
            }
            $script:logger.LogWarning('UI', 'User forced close after 10s shutdown timeout.')
            Save-AppSettingsSafe
            $script:window.Close()
            return
        }

        $script:closingStopwatch.Restart()
        $script:timer.Start()
    }
})

# 非同期 Closing ハンドラ（再入ガード厳守・DCH-015）
$script:window.Add_Closing({
    param($sender, $e)
    if ($script:isClosingPending) {
        if (-not $script:forceClosing) {
            $e.Cancel = $true
        }
        return
    }

    if ($null -eq $script:activeBridge) {
        $script:timer.Stop()
        Save-AppSettingsSafe
        return
    }

    $e.Cancel = $true
    $script:isClosingPending = $true
    $script:activeBridge.RequestCancel()
    Set-AllControlsDisabledForClosing
    $script:txtStatus.Text = '終了処理中です…（一時ファイルを後片付けしています）'
    $script:closingStopwatch = [System.Diagnostics.Stopwatch]::StartNew()
    $script:timer.Start()
})

# 起動時設定復元＆Media Foundation 診断
$loadResult = $script:settingsStore.Load()
$script:txtRipOutputDir.Text = $loadResult.Settings.OutputDirectory
$script:lastOutputDirectory = $loadResult.Settings.OutputDirectory
Set-SelectedBitrate -ComboBox $script:cmbRipQuality -BitrateKbps $loadResult.Settings.DefaultBitrateKbps
Set-SelectedBitrate -ComboBox $script:cmbConvertQuality -BitrateKbps $loadResult.Settings.DefaultBitrateKbps

# タブ1/タブ2の音質プリセット相互同期（再入ガード付き）
$script:isSyncingQualityCombo = $false
$script:cmbRipQuality.Add_SelectionChanged({
    if ($script:isSyncingQualityCombo) { return }
    $script:isSyncingQualityCombo = $true
    try {
        $bitrate = Get-SelectedBitrate -ComboBox $script:cmbRipQuality
        Set-SelectedBitrate -ComboBox $script:cmbConvertQuality -BitrateKbps $bitrate
    }
    finally {
        $script:isSyncingQualityCombo = $false
    }
})
$script:cmbConvertQuality.Add_SelectionChanged({
    if ($script:isSyncingQualityCombo) { return }
    $script:isSyncingQualityCombo = $true
    try {
        $bitrate = Get-SelectedBitrate -ComboBox $script:cmbConvertQuality
        Set-SelectedBitrate -ComboBox $script:cmbRipQuality -BitrateKbps $bitrate
    }
    finally {
        $script:isSyncingQualityCombo = $false
    }
})

if ($loadResult.Settings.ConvertOutputMode -eq [EasyCdMp3.Core.ConvertOutputMode]::CustomDirectory) {
    $script:radOutputCustomFolder.IsChecked = $true
} else {
    $script:radOutputSameFolder.IsChecked = $true
}
$script:txtConvertOutputDir.Text = $loadResult.Settings.ConvertOutputDirectory
if ($loadResult.WasRecovered) {
    $script:txtStatus.Text = ($loadResult.WarningMessage -replace "`r|`n", ' ')
    Append-TechDetail ("Settings recovered from: " + $loadResult.SettingsFilePath)
}

$script:mfDiag = [EasyCdMp3.Windows.MediaFoundationDiagnostics]::CheckAvailability($script:logger)
if (-not $script:mfDiag.IsAvailable) {
    Append-TechDetail ("MF unavailable: " + $script:mfDiag.TechnicalDetail)
    $msg = [EasyCdMp3.Core.ErrorCatalog]::FormatUserMessage([EasyCdMp3.Core.AppErrorCode]::MediaFoundationMp3Unavailable)
    $script:txtStatus.Text = ($msg -replace "`r|`n", ' ')
    [System.Windows.MessageBox]::Show(
        $msg,
        'MP3 機能の確認',
        [System.Windows.MessageBoxButton]::OK,
        [System.Windows.MessageBoxImage]::Warning
    ) | Out-Null
} else {
    Append-TechDetail $script:mfDiag.TechnicalDetail
}

# ボタンイベント配線
$script:btnReloadDrive.Add_Click({
    $selectedDrive = $script:cmbDrives.SelectedItem
    if ($null -eq $selectedDrive -or $selectedDrive.IsVirtual) {
        $null = Start-BackgroundJob -JobKind 'enumerate-drives' -CanCancel $false -Parameters @{ Logger = $script:logger } -WorkerScript {
            param($Bridge, $Logger)
            try {
                $backend = New-Object EasyCdMp3.Windows.Win32CdDriveBackend($Logger)
                $Bridge.Complete($backend.EnumerateDrives())
            }
            catch [EasyCdMp3.Core.AppException] {
                $Bridge.Fail($_.Exception.ErrorCode, $_.Exception.UserMessage, $_.Exception.TechnicalDetail)
            }
            catch {
                $Bridge.Fail([EasyCdMp3.Core.AppErrorCode]::CdDriveNotFound, [EasyCdMp3.Core.ErrorCatalog]::FormatUserMessage([EasyCdMp3.Core.AppErrorCode]::CdDriveNotFound), $_.Exception.GetType().Name)
            }
        }
        return
    }

    $driveLetter = [string]$selectedDrive.DriveLetter
    $script:txtStatus.Text = "$driveLetter ドライブの CD 情報を読み取っています…"
    $null = Start-BackgroundJob -JobKind 'read-toc' -CanCancel $false -Parameters @{ DriveLetter = $driveLetter; Logger = $script:logger } -WorkerScript {
        param($Bridge, $DriveLetter, $Logger)
        try {
            $backend = New-Object EasyCdMp3.Windows.Win32CdDriveBackend($Logger)
            $toc = $backend.ReadToc($DriveLetter)
            $Bridge.Complete([PSCustomObject]@{ Toc = $toc; DriveLetter = $DriveLetter; IsVirtual = $false })
        }
        catch [EasyCdMp3.Core.AppException] {
            $Bridge.Fail($_.Exception.ErrorCode, $_.Exception.UserMessage, $_.Exception.TechnicalDetail)
        }
        catch {
            $Bridge.Fail([EasyCdMp3.Core.AppErrorCode]::CdTocInvalid, [EasyCdMp3.Core.ErrorCatalog]::FormatUserMessage([EasyCdMp3.Core.AppErrorCode]::CdTocInvalid), $_.Exception.GetType().Name)
        }
    }
})

$script:btnEjectDrive.Add_Click({
    $selectedDrive = $script:cmbDrives.SelectedItem
    if ($null -eq $selectedDrive -or $selectedDrive.IsVirtual) {
        $script:txtStatus.Text = '取り出せる物理 CD ドライブが選択されていません。'
        return
    }
    $driveLetter = [string]$selectedDrive.DriveLetter
    $script:txtStatus.Text = "$driveLetter ドライブを取り出しています…"
    $null = Start-BackgroundJob -JobKind 'eject-drive' -CanCancel $false -Parameters @{ DriveLetter = $driveLetter; Logger = $script:logger } -WorkerScript {
        param($Bridge, $DriveLetter, $Logger)
        try {
            $backend = New-Object EasyCdMp3.Windows.Win32CdDriveBackend($Logger)
            $backend.Eject($DriveLetter)
            $Bridge.Complete($true)
        }
        catch [EasyCdMp3.Core.AppException] {
            $Bridge.Fail($_.Exception.ErrorCode, $_.Exception.UserMessage, $_.Exception.TechnicalDetail)
        }
        catch {
            $Bridge.Fail([EasyCdMp3.Core.AppErrorCode]::CdReadError, [EasyCdMp3.Core.ErrorCatalog]::FormatUserMessage([EasyCdMp3.Core.AppErrorCode]::CdReadError), $_.Exception.GetType().Name)
        }
    }
})

$script:btnLoadVirtualCd.Add_Click({
    $script:txtStatus.Text = 'テスト用仮想 CD を読み込んでいます…'
    $null = Start-BackgroundJob -JobKind 'read-toc' -CanCancel $false -Parameters @{} -WorkerScript {
        param($Bridge)
        try {
            $backend = New-Object EasyCdMp3.Core.VirtualCdBackend
            $toc = $backend.ReadToc([EasyCdMp3.Core.VirtualCdBackend]::VirtualDriveLetter)
            $Bridge.Complete([PSCustomObject]@{ Toc = $toc; DriveLetter = [EasyCdMp3.Core.VirtualCdBackend]::VirtualDriveLetter; IsVirtual = $true })
        }
        catch {
            $Bridge.Fail([EasyCdMp3.Core.AppErrorCode]::Unknown, [EasyCdMp3.Core.ErrorCatalog]::FormatUserMessage([EasyCdMp3.Core.AppErrorCode]::Unknown), $_.Exception.GetType().Name)
        }
    }
})

$script:btnSelectAllTracks.Add_Click({
    foreach ($row in $script:trackViewItems) { $row.IsSelected = $true }
    $script:listTracks.Items.Refresh()
    Update-TrackSummary
})

$script:btnUnselectAllTracks.Add_Click({
    foreach ($row in $script:trackViewItems) { $row.IsSelected = $false }
    $script:listTracks.Items.Refresh()
    Update-TrackSummary
})

$script:btnSelectCover.Add_Click({
    $dlg = New-Object System.Windows.Forms.OpenFileDialog
    $dlg.Filter = '画像ファイル (*.jpg;*.jpeg;*.png)|*.jpg;*.jpeg;*.png'
    $dlg.Title = 'ジャケット画像を選ぶ'
    if ($dlg.ShowDialog() -eq [System.Windows.Forms.DialogResult]::OK) {
        try {
            $fi = New-Object System.IO.FileInfo($dlg.FileName)
            if ($fi.Length -gt [EasyCdMp3.Core.ImageValidator]::MaxImageBytes) {
                Set-CoverPreviewBytes -ImageBytes $null -MimeType $null
                [System.Windows.MessageBox]::Show(
                    [EasyCdMp3.Core.ErrorCatalog]::FormatUserMessage([EasyCdMp3.Core.AppErrorCode]::InvalidCoverImage),
                    'ジャケット画像エラー',
                    [System.Windows.MessageBoxButton]::OK,
                    [System.Windows.MessageBoxImage]::Warning
                ) | Out-Null
                return
            }
            $bytes = [System.IO.File]::ReadAllBytes($dlg.FileName)
            $ext = [System.IO.Path]::GetExtension($dlg.FileName).ToLowerInvariant()
            $mime = if ($ext -eq '.png') { 'image/png' } else { 'image/jpeg' }
            Set-CoverPreviewBytes -ImageBytes $bytes -MimeType $mime
        }
        catch {
            Append-TechDetail ("Cover read error: " + $_.Exception.GetType().Name)
        }
    }
})

$script:btnLookupDiscId.Add_Click({
    if ($null -eq $script:currentToc -or [string]::IsNullOrWhiteSpace($script:currentToc.DiscId)) {
        $script:txtStatus.Text = '先に CD を読み込んでください。'
        return
    }
    $discId = [string]$script:currentToc.DiscId
    $script:txtStatus.Text = 'MusicBrainz から CD 情報を検索しています…'
    $null = Start-BackgroundJob -JobKind 'lookup-discid' -CanCancel $true -Parameters @{ DiscId = $discId; Logger = $script:logger } -WorkerScript {
        param($Bridge, $DiscId, $Logger)
        try {
            $transport = New-Object EasyCdMp3.Windows.HttpsWebRequestTransport
            $client = New-Object EasyCdMp3.Core.MetadataLookupClient($transport, $Logger)
            $res = $client.LookupByDiscId($DiscId, $true, $Bridge.Token)
            if ($Bridge.IsCancelRequested) {
                $Bridge.MarkCancelled('')
            } else {
                $Bridge.Complete($res)
            }
        }
        catch [System.OperationCanceledException] {
            $Bridge.MarkCancelled('')
        }
        catch {
            $Bridge.Fail([EasyCdMp3.Core.AppErrorCode]::LookupFailed, [EasyCdMp3.Core.ErrorCatalog]::FormatUserMessage([EasyCdMp3.Core.AppErrorCode]::LookupFailed), $_.Exception.GetType().Name)
        }
    }
})

$script:btnLookupKeyword.Add_Click({
    $query = $script:txtLookupQuery.Text
    if ([string]::IsNullOrWhiteSpace($query)) {
        $query = ($script:txtAlbumArtist.Text + ' ' + $script:txtAlbumTitle.Text).Trim()
    }
    if ([string]::IsNullOrWhiteSpace($query)) {
        $script:txtStatus.Text = '検索するアルバム名やアーティスト名を入力してください。'
        return
    }
    $script:txtStatus.Text = 'オンラインでアルバム情報を検索しています…'
    $null = Start-BackgroundJob -JobKind 'lookup-keyword' -CanCancel $true -Parameters @{ Query = $query; Logger = $script:logger } -WorkerScript {
        param($Bridge, $Query, $Logger)
        try {
            $transport = New-Object EasyCdMp3.Windows.HttpsWebRequestTransport
            $client = New-Object EasyCdMp3.Core.MetadataLookupClient($transport, $Logger)
            $res = $client.SearchByKeyword($Query, $true, $Bridge.Token)
            if ($Bridge.IsCancelRequested) {
                $Bridge.MarkCancelled('')
            } else {
                $Bridge.Complete($res)
            }
        }
        catch [System.OperationCanceledException] {
            $Bridge.MarkCancelled('')
        }
        catch {
            $Bridge.Fail([EasyCdMp3.Core.AppErrorCode]::LookupFailed, [EasyCdMp3.Core.ErrorCatalog]::FormatUserMessage([EasyCdMp3.Core.AppErrorCode]::LookupFailed), $_.Exception.GetType().Name)
        }
    }
})

$script:btnBrowseRipOutputDir.Add_Click({
    $dlg = New-Object System.Windows.Forms.FolderBrowserDialog
    $dlg.SelectedPath = $script:txtRipOutputDir.Text
    if ($dlg.ShowDialog() -eq [System.Windows.Forms.DialogResult]::OK) {
        $script:txtRipOutputDir.Text = $dlg.SelectedPath
        $script:lastOutputDirectory = $dlg.SelectedPath
        Save-AppSettingsSafe
    }
})

$script:btnBrowseConvertOutputDir.Add_Click({
    $dlg = New-Object System.Windows.Forms.FolderBrowserDialog
    $dlg.SelectedPath = if ([string]::IsNullOrWhiteSpace($script:txtConvertOutputDir.Text)) { $script:defaultMusicDir } else { $script:txtConvertOutputDir.Text }
    if ($dlg.ShowDialog() -eq [System.Windows.Forms.DialogResult]::OK) {
        $script:txtConvertOutputDir.Text = $dlg.SelectedPath
        $script:radOutputCustomFolder.IsChecked = $true
        $script:lastOutputDirectory = $dlg.SelectedPath
        Save-AppSettingsSafe
    }
})

$script:btnStartRip.Add_Click({
    if ($null -eq $script:currentToc) {
        $script:txtStatus.Text = '先に CD を読み込むか、「テスト用仮想CDを読み込む」を押してください。'
        return
    }
    $selectedTracks = New-Object 'System.Collections.Generic.List[EasyCdMp3.Core.CdTrack]'
    foreach ($row in $script:trackViewItems) {
        if ($row.IsSelected) {
            $tr = New-Object EasyCdMp3.Core.CdTrack
            $tr.TrackNumber = $row.TrackNumber
            $tr.StartLba = $row.StartLba
            $tr.EndLbaExclusive = $row.EndLbaExclusive
            $tr.SectorCount = $row.SectorCount
            $tr.DurationSeconds = $row.DurationSeconds
            $tr.Control = $row.Control
            $tr.IsAudio = $row.IsAudio
            $tr.IsSelected = $true
            $tr.Title = $row.Title
            $tr.Artist = $row.Artist
            $selectedTracks.Add($tr)
        }
    }
    if ($selectedTracks.Count -eq 0) {
        $script:txtStatus.Text = [EasyCdMp3.Core.ErrorCatalog]::Get([EasyCdMp3.Core.AppErrorCode]::NoTracksSelected).Message
        return
    }

    $req = New-Object EasyCdMp3.Core.RipRequest
    $req.DriveLetter = $script:currentDriveLetter
    $req.Toc = $script:currentToc
    $req.SelectedTracks = $selectedTracks
    $req.AlbumTitle = $script:txtAlbumTitle.Text
    $req.AlbumArtist = $script:txtAlbumArtist.Text
    $yearVal = 0
    if ([int]::TryParse($script:txtAlbumYear.Text, [ref]$yearVal) -and $yearVal -ge 1000 -and $yearVal -le 9999) {
        $req.Year = $yearVal
    }
    $req.CoverImageBytes = $script:coverImageBytes
    $req.CoverMimeType = $script:coverMimeType
    $req.OutputDirectory = $script:txtRipOutputDir.Text
    $bitrate = Get-SelectedBitrate -ComboBox $script:cmbRipQuality
    $req.Quality = New-Object EasyCdMp3.Core.AudioQuality($bitrate, 2, 44100)

    Save-AppSettingsSafe
    $script:txtStatus.Text = 'CD の取り込みを開始しています…'
    $null = Start-BackgroundJob -JobKind 'rip' -CanCancel $true -Parameters @{ Request = $req; IsVirtual = $script:isVirtualCdActive; Logger = $script:logger } -WorkerScript {
        param($Bridge, $Request, $IsVirtual, $Logger)
        try {
            $backend = if ($IsVirtual) { New-Object EasyCdMp3.Core.VirtualCdBackend } else { New-Object EasyCdMp3.Windows.Win32CdDriveBackend($Logger) }
            $transcoder = New-Object EasyCdMp3.Windows.MediaFoundationTranscoder($Logger)
            $fs = New-Object EasyCdMp3.Core.SystemFileSystem
            $clock = New-Object EasyCdMp3.Core.SystemClock
            $pipeline = New-Object EasyCdMp3.Core.RipPipeline($backend, $transcoder, $fs, $clock, $Logger)
            $res = $pipeline.Execute($Request, $Bridge, $Bridge.Token)
            if ($res.Status -eq [EasyCdMp3.Core.JobCompletionStatus]::Cancelled) {
                $Bridge.MarkCancelled($res.UserMessage)
            } else {
                $Bridge.Complete($res)
            }
        }
        catch [System.OperationCanceledException] {
            $Bridge.MarkCancelled('')
        }
        catch [EasyCdMp3.Core.AppException] {
            $Bridge.Fail($_.Exception.ErrorCode, $_.Exception.UserMessage, $_.Exception.TechnicalDetail)
        }
        catch {
            $Bridge.Fail([EasyCdMp3.Core.AppErrorCode]::Unknown, [EasyCdMp3.Core.ErrorCatalog]::FormatUserMessage([EasyCdMp3.Core.AppErrorCode]::Unknown), $_.Exception.GetType().Name)
        }
    }
})

# D&D・ファイル/フォルダ追加（UI スレッドはルートパス配列のみ渡してバックグラウンド展開）
function Queue-ExpandRootPaths {
    param([string[]]$RootPaths)
    if ($null -eq $RootPaths -or $RootPaths.Length -eq 0) { return }
    $list = New-Object 'System.Collections.Generic.List[string]'
    foreach ($p in $RootPaths) {
        if (-not [string]::IsNullOrWhiteSpace($p)) { $list.Add($p) }
    }
    if ($list.Count -eq 0) { return }

    $script:txtStatus.Text = '追加されたファイル・フォルダを確認しています…'
    $null = Start-BackgroundJob -JobKind 'expand-inputs' -CanCancel $true -Parameters @{ RootPaths = $list; Logger = $script:logger } -WorkerScript {
        param($Bridge, $RootPaths, $Logger)
        try {
            $transcoder = New-Object EasyCdMp3.Windows.MediaFoundationTranscoder($Logger)
            $fs = New-Object EasyCdMp3.Core.SystemFileSystem
            $pipeline = New-Object EasyCdMp3.Core.BatchConversionPipeline($transcoder, $fs, $Logger)
            $warnings = $null
            $items = $pipeline.BuildConversionItems($RootPaths, $Bridge.Token, [ref]$warnings)
            $Bridge.Complete([PSCustomObject]@{ Items = $items; Warnings = $warnings })
        }
        catch [System.OperationCanceledException] {
            $Bridge.MarkCancelled('')
        }
        catch {
            $Bridge.Fail([EasyCdMp3.Core.AppErrorCode]::Unknown, [EasyCdMp3.Core.ErrorCatalog]::FormatUserMessage([EasyCdMp3.Core.AppErrorCode]::Unknown), $_.Exception.GetType().Name)
        }
    }
}

$script:dropZoneBorder.Add_DragOver({
    param($sender, $e)
    if ($e.Data.GetDataPresent([System.Windows.DataFormats]::FileDrop)) {
        $e.Effects = [System.Windows.DragDropEffects]::Copy
    } else {
        $e.Effects = [System.Windows.DragDropEffects]::None
    }
    $e.Handled = $true
})

$script:dropZoneBorder.Add_Drop({
    param($sender, $e)
    if ($null -ne $script:activeBridge) { return }
    if ($e.Data.GetDataPresent([System.Windows.DataFormats]::FileDrop)) {
        $paths = [string[]]$e.Data.GetData([System.Windows.DataFormats]::FileDrop)
        Queue-ExpandRootPaths -RootPaths $paths
    }
    $e.Handled = $true
})

$script:btnAddFiles.Add_Click({
    $dlg = New-Object System.Windows.Forms.OpenFileDialog
    $dlg.Multiselect = $true
    $dlg.Filter = '対応音源 (*.wav;*.flac;*.m4a;*.aac;*.wma;*.mp3;*.mp4)|*.wav;*.flac;*.m4a;*.aac;*.wma;*.mp3;*.mp4|すべてのファイル (*.*)|*.*'
    $dlg.Title = '変換する音源ファイルを選ぶ'
    if ($dlg.ShowDialog() -eq [System.Windows.Forms.DialogResult]::OK) {
        Queue-ExpandRootPaths -RootPaths $dlg.FileNames
    }
})

$script:btnAddFolder.Add_Click({
    $dlg = New-Object System.Windows.Forms.FolderBrowserDialog
    if ($dlg.ShowDialog() -eq [System.Windows.Forms.DialogResult]::OK) {
        Queue-ExpandRootPaths -RootPaths @($dlg.SelectedPath)
    }
})

$script:btnRemoveSelectedFile.Add_Click({
    $selected = @($script:listConvertItems.SelectedItems)
    foreach ($item in $selected) {
        $null = $script:convertViewItems.Remove($item)
    }
})

$script:btnClearFiles.Add_Click({
    $script:convertViewItems.Clear()
})

$script:btnStartConvert.Add_Click({
    if ($script:convertViewItems.Count -eq 0) {
        $script:txtStatus.Text = '変換するファイルを追加してください。'
        return
    }
    $req = New-Object EasyCdMp3.Core.BatchConversionRequest
    foreach ($row in $script:convertViewItems) {
        $req.InputPaths.Add($row.SourcePath)
        $row.StatusText = '待機中'
        $row.Message = ''
    }
    $script:listConvertItems.Items.Refresh()

    if ($script:radOutputCustomFolder.IsChecked) {
        $req.OutputMode = [EasyCdMp3.Core.ConvertOutputMode]::CustomDirectory
        $req.OutputDirectory = $script:txtConvertOutputDir.Text
    } else {
        $req.OutputMode = [EasyCdMp3.Core.ConvertOutputMode]::SameAsSource
        $req.OutputDirectory = ''
    }
    $bitrate = Get-SelectedBitrate -ComboBox $script:cmbConvertQuality
    $req.Quality = New-Object EasyCdMp3.Core.AudioQuality($bitrate, 2, 44100)
    $req.PreserveExistingTags = $true

    Save-AppSettingsSafe
    $script:txtStatus.Text = 'MP3 変換を開始しています…'
    $null = Start-BackgroundJob -JobKind 'convert' -CanCancel $true -Parameters @{ Request = $req; Logger = $script:logger } -WorkerScript {
        param($Bridge, $Request, $Logger)
        try {
            $transcoder = New-Object EasyCdMp3.Windows.MediaFoundationTranscoder($Logger)
            $fs = New-Object EasyCdMp3.Core.SystemFileSystem
            $pipeline = New-Object EasyCdMp3.Core.BatchConversionPipeline($transcoder, $fs, $Logger)
            $res = $pipeline.Execute($Request, $Bridge, $Bridge.Token)
            if ($res.Status -eq [EasyCdMp3.Core.JobCompletionStatus]::Cancelled) {
                $Bridge.MarkCancelled($res.UserMessage)
            } else {
                $Bridge.Complete($res)
            }
        }
        catch [System.OperationCanceledException] {
            $Bridge.MarkCancelled('')
        }
        catch [EasyCdMp3.Core.AppException] {
            $Bridge.Fail($_.Exception.ErrorCode, $_.Exception.UserMessage, $_.Exception.TechnicalDetail)
        }
        catch {
            $Bridge.Fail([EasyCdMp3.Core.AppErrorCode]::Unknown, [EasyCdMp3.Core.ErrorCatalog]::FormatUserMessage([EasyCdMp3.Core.AppErrorCode]::Unknown), $_.Exception.GetType().Name)
        }
    }
})

$script:btnCancel.Add_Click({
    if ($null -ne $script:activeBridge) {
        $script:activeBridge.RequestCancel()
        $script:btnCancel.IsEnabled = $false
        $script:txtStatus.Text = '中止しています…（一時ファイルを片付けています）'
    }
})

$script:btnOpenOutputFolder.Add_Click({
    Open-SafeOutputFolder -TargetPath $script:lastOutputDirectory
})

# 起動後の初期ドライブ検出（バックグラウンド実行）
$script:window.Add_ContentRendered({
    $null = Start-BackgroundJob -JobKind 'enumerate-drives' -CanCancel $false -Parameters @{ Logger = $script:logger } -WorkerScript {
        param($Bridge, $Logger)
        try {
            $backend = New-Object EasyCdMp3.Windows.Win32CdDriveBackend($Logger)
            $Bridge.Complete($backend.EnumerateDrives())
        }
        catch {
            $Bridge.Fail([EasyCdMp3.Core.AppErrorCode]::CdDriveNotFound, [EasyCdMp3.Core.ErrorCatalog]::FormatUserMessage([EasyCdMp3.Core.AppErrorCode]::CdDriveNotFound), $_.Exception.GetType().Name)
        }
    }
})

try {
    $null = $script:window.ShowDialog()
}
catch {
    $script:logger.LogError('UI', [EasyCdMp3.Core.AppErrorCode]::Unknown, $_.Exception.GetType().Name, $null, $null)
    [System.Windows.MessageBox]::Show(
        [EasyCdMp3.Core.ErrorCatalog]::FormatUserMessage([EasyCdMp3.Core.AppErrorCode]::Unknown),
        'EasyCdMp3 エラー',
        [System.Windows.MessageBoxButton]::OK,
        [System.Windows.MessageBoxImage]::Error
    ) | Out-Null
    exit 1
}
