Add-Type -AssemblyName UIAutomationClient, UIAutomationTypes
$root = [System.Windows.Automation.AutomationElement]::RootElement
$cond = New-Object System.Windows.Automation.PropertyCondition -ArgumentList @(
    [System.Windows.Automation.AutomationElement]::NameProperty, "GlassDeck 启动面板")
$w = $root.FindFirst([System.Windows.Automation.TreeScope]::Children, $cond)
if ($null -eq $w) { "no panel"; return }

$btnCond = New-Object System.Windows.Automation.PropertyCondition -ArgumentList @(
    [System.Windows.Automation.AutomationElement]::ControlTypeProperty,
    [System.Windows.Automation.ControlType]::Button)
$btns = $w.FindAll([System.Windows.Automation.TreeScope]::Descendants, $btnCond)
foreach ($b in $btns) {
    $r = $b.Current.BoundingRectangle
    "$($b.Current.Name) | id=$($b.Current.AutomationId) | $([int]$r.X),$([int]$r.Y) $([int]$r.Width)x$([int]$r.Height)"
}
