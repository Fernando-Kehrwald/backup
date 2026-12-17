<#
  Teste da interface no Windows (usado pelo GitHub Actions).
  Abre o Servidor e o Cliente na mesma máquina, clica nos botões com UI Automation,
  tira prints de cada tela e grava tudo em $Out (e no log, em base64, para análise).
#>
param(
    [string]$Dist = "dist",
    [string]$Out = "ui-prints",
    [switch]$Base64ToLog
)
$ErrorActionPreference = 'Continue'
Add-Type -AssemblyName UIAutomationClient, UIAutomationTypes, System.Drawing, System.Windows.Forms

Add-Type -ReferencedAssemblies System.Drawing -TypeDefinition @"
using System;
using System.Drawing;
using System.Drawing.Imaging;
using System.Runtime.InteropServices;
public static class Snap {
    [StructLayout(LayoutKind.Sequential)] public struct RECT { public int L, T, R, B; }
    [DllImport("user32.dll")] public static extern bool GetWindowRect(IntPtr h, out RECT r);
    [DllImport("user32.dll")] public static extern bool PrintWindow(IntPtr h, IntPtr hdc, uint flags);
    [DllImport("user32.dll")] public static extern bool MoveWindow(IntPtr h, int x, int y, int w, int hh, bool repaint);
    [DllImport("user32.dll")] public static extern bool SetForegroundWindow(IntPtr h);
    [DllImport("user32.dll")] public static extern bool SetProcessDPIAware();
    public static void Save(IntPtr h, string path) {
        RECT r; GetWindowRect(h, out r);
        int w = Math.Max(1, r.R - r.L), hh = Math.Max(1, r.B - r.T);
        using (var bmp = new Bitmap(w, hh)) {
            using (var g = Graphics.FromImage(bmp)) {
                IntPtr hdc = g.GetHdc();
                PrintWindow(h, hdc, 2);
                g.ReleaseHdc(hdc);
            }
            bmp.Save(path, ImageFormat.Png);
        }
    }
}
"@
[Snap]::SetProcessDPIAware() | Out-Null

$AE = [System.Windows.Automation.AutomationElement]
$TS = [System.Windows.Automation.TreeScope]
$CT = [System.Windows.Automation.ControlType]
New-Item -ItemType Directory -Force $Out | Out-Null
$script:shotN = 0
$script:problems = New-Object System.Collections.Generic.List[string]

function Log($m) { Write-Host "[ui] $m" }
function Problem($m) { Write-Host "[ui][PROBLEMA] $m"; $script:problems.Add($m) }

function TopWindows {
    $AE::RootElement.FindAll($TS::Children, [System.Windows.Automation.Condition]::TrueCondition)
}

function Wait-Window([string]$like, [int]$timeout = 20) {
    $sw = [Diagnostics.Stopwatch]::StartNew()
    while ($sw.Elapsed.TotalSeconds -lt $timeout) {
        foreach ($w in TopWindows) {
            try { if ($w.Current.Name -like $like) { return $w } } catch { }
            # diálogos modais WPF aparecem como filhos da janela dona
            try {
                $kids = $w.FindAll($TS::Children, (New-Object System.Windows.Automation.PropertyCondition($AE::ControlTypeProperty, $CT::Window)))
                foreach ($k in $kids) { if ($k.Current.Name -like $like) { return $k } }
            } catch { }
        }
        Start-Sleep -Milliseconds 300
    }
    return $null
}

function Hwnd($el) { [IntPtr]$el.Current.NativeWindowHandle }

function Shot($el, [string]$name) {
    if (-not $el) { Problem "sem janela para o print $name"; return }
    $script:shotN++
    $file = Join-Path $Out ("{0:D2}-{1}.png" -f $script:shotN, $name)
    try {
        $h = Hwnd $el
        [Snap]::SetForegroundWindow($h) | Out-Null
        Start-Sleep -Milliseconds 400
        [Snap]::Save($h, $file)
        Log "print: $file"
    } catch { Problem "falha no print $name : $_" }
}

function All($root) { $root.FindAll($TS::Descendants, [System.Windows.Automation.Condition]::TrueCondition) }

function Find([object]$root, [string]$like, $type = $null, [int]$timeout = 5) {
    $sw = [Diagnostics.Stopwatch]::StartNew()
    do {
        foreach ($e in (All $root)) {
            try {
                if (($e.Current.Name -like $like -or $e.Current.AutomationId -like $like) -and ($null -eq $type -or $e.Current.ControlType -eq $type)) { return $e }
            } catch { }
        }
        Start-Sleep -Milliseconds 300
    } while ($sw.Elapsed.TotalSeconds -lt $timeout)
    return $null
}

function Click([object]$root, [string]$like, $type = $CT::Button) {
    $e = Find $root $like $type 2
    if (-not $e) {
        # botões com ícone + texto: encontra o texto e sobe até o botão
        $t = Find $root $like $CT::Text 3
        $walker = [System.Windows.Automation.TreeWalker]::RawViewWalker
        while ($t -and $t.Current.ControlType -ne $CT::Button) { $t = $walker.GetParent($t) }
        $e = $t
    }
    if (-not $e) { Problem "botão não encontrado: $like"; return $false }
    if (-not $e.Current.IsEnabled) { Problem "botão desativado: $like"; return $false }
    try {
        $p = $null
        if ($e.TryGetCurrentPattern([System.Windows.Automation.InvokePattern]::Pattern, [ref]$p)) { $p.Invoke() }
        elseif ($e.TryGetCurrentPattern([System.Windows.Automation.TogglePattern]::Pattern, [ref]$p)) { $p.Toggle() }
        elseif ($e.TryGetCurrentPattern([System.Windows.Automation.SelectionItemPattern]::Pattern, [ref]$p)) { $p.Select() }
        else { Problem "sem padrão de clique: $like"; return $false }
        Log "clique: $like"
        Start-Sleep -Milliseconds 700
        return $true
    } catch { Problem "erro ao clicar em $like : $_"; return $false }
}

function SetText([object]$root, [string]$id, [string]$text) {
    $e = Find $root $id $CT::Edit
    if (-not $e) { Problem "campo não encontrado: $id"; return }
    $p = $null
    if ($e.TryGetCurrentPattern([System.Windows.Automation.ValuePattern]::Pattern, [ref]$p)) { $p.SetValue($text) }
}

function SelectItem($el) {
    $p = $null
    if ($el -and $el.TryGetCurrentPattern([System.Windows.Automation.SelectionItemPattern]::Pattern, [ref]$p)) { $p.Select(); return $true }
    return $false
}

function Dump($el, [string]$name) {
    if (-not $el) { return }
    $file = Join-Path $Out ("{0:D2}-{1}.txt" -f ($script:shotN), $name)
    $lines = foreach ($e in (All $el)) {
        try {
            $n = $e.Current.Name; if ([string]::IsNullOrWhiteSpace($n)) { continue }
            "{0,-14} {1}" -f $e.Current.ControlType.ProgrammaticName.Replace('ControlType.', ''), $n
        } catch { }
    }
    $lines | Set-Content -Encoding UTF8 $file
}

# Fecha caixas de mensagem inesperadas e registra o texto.
function Close-MessageBoxes([string]$answer = 'OK') {
    # caixas de mensagem podem ser janelas de topo ou filhas (no UIA) da janela dona
    $cond = New-Object System.Windows.Automation.PropertyCondition([System.Windows.Automation.AutomationElement]::ClassNameProperty, '#32770')
    $cands = @()
    foreach ($t in @(TopWindows)) {
        try {
            if ($t.Current.ClassName -eq '#32770') { $cands += $t }
            elseif ($t.Current.ProcessId -eq $srv.Id -or ($cli -and $t.Current.ProcessId -eq $cli.Id)) { $cands += @($t.FindAll($TS::Descendants, $cond)) }
        } catch { }
    }
    foreach ($w in $cands) {
        try {
            $txt = (All $w | Where-Object { $_.Current.ControlType -eq $CT::Text -or $_.Current.ControlType -eq $CT::Pane } | ForEach-Object { $_.Current.Name } | Where-Object { $_ }) -join ' | '
            Log "caixa de mensagem: [$($w.Current.Name)] $txt"
            Shot $w "mensagem"
            $btn = $null
            foreach ($b in @($answer, 'Sim', 'Yes', 'OK')) {
                $btn = Find $w $b $null 1
                if ($btn) { break }
            }
            if (-not $btn) { continue }
            $p = $null
            if ($btn.TryGetCurrentPattern([System.Windows.Automation.InvokePattern]::Pattern, [ref]$p)) { $p.Invoke() }
            else {
                # botões de MessageBox às vezes aparecem sem InvokePattern: foca e pressiona espaço
                $btn.SetFocus(); Start-Sleep -Milliseconds 200
                [System.Windows.Forms.SendKeys]::SendWait(' ')
            }
            Log "  respondido: $($btn.Current.Name)"
            Start-Sleep 1
        } catch { Log "  falha ao responder caixa: $_" }
    }
}

# ------------------------------------------------------------------ preparação
$docs = [Environment]::GetFolderPath('MyDocuments')
$desk = [Environment]::GetFolderPath('Desktop')
$pics = [Environment]::GetFolderPath('MyPictures')
New-Item -ItemType Directory -Force "$docs\Planos de aula", "$pics\Festa", "C:\Material Escolar" | Out-Null
"plano de aula" | Set-Content "$docs\Planos de aula\plano 1.docx"
"notas" | Set-Content "$docs\notas.xlsx"
"chamada" | Set-Content "$desk\lista de chamada.txt"
$rnd = New-Object byte[] 3000000; (New-Object Random 1).NextBytes($rnd); [IO.File]::WriteAllBytes("$pics\Festa\video.mp4", $rnd)
"material" | Set-Content "C:\Material Escolar\aula.docx"
$dest = "C:\BackupsTeste"

# ------------------------------------------------------------------ servidor
$srvExe = (Resolve-Path "$Dist\Servidor.exe").Path
$cliExe = (Resolve-Path "$Dist\Cliente.exe").Path
Log "abrindo servidor"
$srv = Start-Process $srvExe -ArgumentList "--destino", $dest -PassThru
$main = Wait-Window '*Servidor*' 40
if (-not $main) { Problem "janela do servidor não abriu"; Close-MessageBoxes; $main = Wait-Window '*Servidor*' 20 }
if ($main) { [Snap]::MoveWindow((Hwnd $main), 0, 0, 1500, 900, $true) | Out-Null }
Start-Sleep 2
Close-MessageBoxes
Shot $main "servidor-inicial"
Dump $main "servidor-inicial"

# ------------------------------------------------------------------ cliente
Log "abrindo cliente"
$cli = Start-Process $cliExe -ArgumentList "127.0.0.1" -PassThru
$cw = Wait-Window '*Cliente*' 40
Start-Sleep 6
Shot $cw "cliente-conectado"
Dump $cw "cliente-conectado"

Start-Sleep 2
Shot $main "servidor-com-notebook"
Dump $main "servidor-com-notebook"

# seleciona a linha do notebook
$row = Find $main '*' $CT::DataItem 10
if (-not $row) { Problem "nenhuma linha na tabela de computadores" }
elseif (-not (SelectItem $row)) { Problem "não foi possível selecionar a linha" }
Start-Sleep 1
Shot $main "servidor-selecionado"
Dump $main "servidor-selecionado"

# --- identificação
if (Click $main 'Identifica*') {
    $dlg = Wait-Window 'Editar identifica*' 10
    if ($dlg) {
        SetText $dlg 'TxtResponsible' 'Maria Silva'
        SetText $dlg 'TxtPatrimony' 'PAT-0001'
        SetText $dlg 'TxtSector' '5o ano'
        Start-Sleep 1
        Shot $dlg "dialogo-identificacao"
        Click $dlg 'Salvar' | Out-Null
    } else { Problem "diálogo de identificação não abriu" }
}
Close-MessageBoxes

# --- configurações
if (Click $main 'Configura*') {
    $dlg = Wait-Window 'Configura*' 10
    if ($dlg) {
        Shot $dlg "config-geral"
        foreach ($tab in 'Arquivos', 'Rede') {
            $t = Find $dlg $tab $CT::TabItem
            if (SelectItem $t) { Start-Sleep 1; Shot $dlg "config-$tab" } else { Problem "aba $tab não encontrada" }
        }
        Click $dlg 'Cancelar' | Out-Null
    } else { Problem "diálogo de configurações não abriu" }
}
Close-MessageBoxes

# --- selecionar pastas
if (Click $main 'Selecionar pastas') {
    $dlg = Wait-Window 'Selecionar pastas*' 10
    if ($dlg) {
        Start-Sleep 4
        $item = Find $dlg '*' $CT::TreeItem 8
        if ($item) {
            $p = $null
            if ($item.TryGetCurrentPattern([System.Windows.Automation.ExpandCollapsePattern]::Pattern, [ref]$p)) { $p.Expand(); Start-Sleep 3 }
        } else { Problem "árvore de pastas vazia" }
        Shot $dlg "selecionar-pastas"
        Dump $dlg "selecionar-pastas"
        Click $dlg 'Cancelar' | Out-Null
    } else { Problem "diálogo de seleção de pastas não abriu" }
}
Close-MessageBoxes

# --- analisar
if (Click $main 'Analisar') {
    $dlg = Wait-Window 'Analisar*' 10
    if ($dlg) {
        $rb = Find $dlg 'RbRapido' $CT::RadioButton
        SelectItem $rb | Out-Null
        Shot $dlg "dialogo-analisar"
        Click $dlg 'Analisar' | Out-Null
        $sw = [Diagnostics.Stopwatch]::StartNew()
        $ok = $null
        while ($sw.Elapsed.TotalSeconds -lt 180) {
            Close-MessageBoxes
            $ok = Find $main 'Analisado' $CT::Text 1
            if ($ok) { break }
            Start-Sleep 3
        }
        if (-not $ok) { Problem "análise não terminou em 3 minutos" } else { Log ("análise concluída em {0:N0} s" -f $sw.Elapsed.TotalSeconds) }
        Shot $main "servidor-apos-analise"
        Dump $main "servidor-apos-analise"
    } else { Problem "diálogo de análise não abriu" }
}

# --- backup
if (Click $main 'Backup do*') {
    $dlg = Wait-Window 'Iniciar backup*' 10
    if ($dlg) {
        $rb = Find $dlg 'RbRapido' $CT::RadioButton
        SelectItem $rb | Out-Null
        Shot $dlg "dialogo-backup"
        Click $dlg 'Iniciar backup' | Out-Null
        Close-MessageBoxes
        Start-Sleep 4
        Shot $main "servidor-transferindo"
        Shot $cw "cliente-transferindo"
        $sw = [Diagnostics.Stopwatch]::StartNew()
        while ($sw.Elapsed.TotalSeconds -lt 240) {
            Close-MessageBoxes
            $done = Find $main 'Conclu?do' $CT::Text 1
            if (-not $done) { $done = Find $main 'Conclu?do com*' $CT::Text 1 }
            if ($done) { break }
            Start-Sleep 3
        }
        if (-not $done) { Problem "backup não concluiu em 4 minutos" }
        Start-Sleep 2
        Shot $main "servidor-backup-concluido"
        Dump $main "servidor-backup-concluido"
        Shot $cw "cliente-apos-backup"
        Dump $cw "cliente-apos-backup"
        $t = Find $main 'Hist*' $CT::TabItem
        if (SelectItem $t) { Start-Sleep 1; Shot $main "servidor-historico" }
        $t = Find $main 'Erros*' $CT::TabItem
        if (SelectItem $t) { Start-Sleep 1; Shot $main "servidor-erros"; Dump $main "servidor-erros" }
        $t = Find $main 'Detalhes' $CT::TabItem
        SelectItem $t | Out-Null
    } else { Problem "diálogo de backup não abriu" }
}

# --- restauração
if (Click $main 'Restaurar aqui') {
    $dlg = Wait-Window 'Restaura*' 10
    if ($dlg) {
        Start-Sleep 1
        $li = Find $dlg '*' $CT::ListItem 5
        if ($li) { SelectItem $li | Out-Null; Start-Sleep 2 } else { Problem "lista de backups vazia na restauração" }
        $rb = Find $dlg 'RbKeepBoth' $CT::RadioButton
        Shot $dlg "dialogo-restauracao"
        Dump $dlg "dialogo-restauracao"
        Click $dlg 'Iniciar restaura*' | Out-Null
        Start-Sleep 2
        Close-MessageBoxes 'Sim'
        $sw = [Diagnostics.Stopwatch]::StartNew()
        Start-Sleep 5
        while ($sw.Elapsed.TotalSeconds -lt 180) {
            Close-MessageBoxes
            $done = Find $main 'Restaura??o: Conclu?do*' $CT::Text 1
            if ($done) { break }
            Start-Sleep 3
        }
        Shot $main "servidor-restauracao"
        Dump $main "servidor-restauracao"
        if (-not $done) { Problem "restauração não concluiu em 3 minutos" }
        Shot $cw "cliente-restauracao"
    } else { Problem "diálogo de restauração não abriu" }
}
Close-MessageBoxes

# ------------------------------------------------------------------ resultados
Get-ChildItem $dest -Recurse -File -ErrorAction SilentlyContinue | Select-Object -First 80 | ForEach-Object { Log ("backup: " + $_.FullName.Substring($dest.Length)) }
Get-ChildItem "$docs" -Recurse -File -ErrorAction SilentlyContinue | Where-Object { $_.FullName -like '*(*' -or $_.FullName -like '*restaurados*' } | ForEach-Object { Log ("restaurado: " + $_.FullName) }
foreach ($f in "$env:LOCALAPPDATA\BackupEscola\erros.log", "$env:TEMP\BackupEscola\cliente-erros.log") {
    if (Test-Path $f) { Problem "log de erros $f :"; Get-Content $f | Select-Object -First 80 | ForEach-Object { Write-Host "    $_" } }
}
$rep = Get-ChildItem $dest -Recurse -Filter 'Relat*rio.html' -ErrorAction SilentlyContinue | Select-Object -First 1
if ($rep) { Copy-Item $rep.FullName (Join-Path $Out 'Relatorio-backup.html') }

if ($srv -and -not $srv.HasExited) { $srv | Stop-Process -Force }
if ($cli -and -not $cli.HasExited) { $cli | Stop-Process -Force }

Write-Host ""
Write-Host "==== PROBLEMAS ENCONTRADOS: $($script:problems.Count) ===="
$script:problems | ForEach-Object { Write-Host " - $_" }

if ($Base64ToLog) {
    foreach ($f in Get-ChildItem $Out -File | Sort-Object Name) {
        $b = [Convert]::ToBase64String([IO.File]::ReadAllBytes($f.FullName))
        Write-Host "##ARQ $($f.Name)"
        for ($i = 0; $i -lt $b.Length; $i += 8000) { Write-Host ("##B " + $b.Substring($i, [Math]::Min(8000, $b.Length - $i))) }
        Write-Host "##FIM"
    }
}
exit 0
