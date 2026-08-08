# Wire two AeroGH demo workflows onto the live Remote Control document.
$ErrorActionPreference = 'Stop'

function CA([string]$s) {
  'new string(new char[]{' + (($s.ToCharArray() | ForEach-Object { '(char)' + [int]$_ }) -join ',') + '})'
}
function GuidCtor([string]$guidText) {
  $g = [Guid]::Parse($guidText)
  $ba = $g.ToByteArray()
  $a = [BitConverter]::ToInt32($ba, 0)
  $b = [BitConverter]::ToInt16($ba, 4)
  $c = [BitConverter]::ToInt16($ba, 6)
  $tail = ($ba[8..15] | ForEach-Object { "$_" }) -join ', '
  return "new System.Guid($a, unchecked((short)$b), unchecked((short)$c), $tail)"
}
function Eval([string]$code) {
  $flat = ($code -split "`r?`n" | ForEach-Object { $_.Trim() }) -join ' '
  if ($flat.Contains([char]34) -or $flat.Contains([char]92)) {
    throw "Eval code contains forbidden quotes/backslashes"
  }
  $resp = Invoke-RestMethod -Uri 'http://localhost:8765/eval' -Method Post -Body ('{"code": "' + $flat + '"}') -ContentType 'application/json' -TimeoutSec 180
  if ($resp.error) { throw ($resp | ConvertTo-Json -Depth 6) }
  return $resp
}

Write-Host 'Building demo workflows on canvas...'

# Component type GUIDs
$gWindBox = GuidCtor '300bfcb8-5e75-49e7-9bee-547b74213910'
$gDomInspect = GuidCtor 'a38c2a77-f0ba-4d2e-bf23-8db1ba687dce'
$gWindCyl = GuidCtor '0abc6a1f-3c78-4c0d-972f-2593b1499e10'
$gUniIn = GuidCtor '95ea0f11-f65d-45de-a13e-acfba5302649'
$gSolver = GuidCtor '70e1f3dc-6035-43dd-860a-c4a9eb1cd25d'
$gRun = GuidCtor '09652fac-4b40-435e-b96c-eed072815b2e'
$gInstall = GuidCtor '1a83fa81-d50f-4f4e-a7b8-bb392a2abedb'
$gPanel = GuidCtor '59e0b89a-e487-49f8-bab8-b5bab16be14c'
$gSlider = GuidCtor '57da07bd-ecab-415d-9d86-af36d7073abc'

$place = Eval @"
System.Guid[] ids = new System.Guid[]{ $gWindBox, $gDomInspect, $gPanel, $gWindCyl, $gPanel, $gSlider, $gUniIn, $gPanel, $gSolver, $gRun, $gPanel, $gInstall, $gPanel };
float[] xs = new float[]{ 220f, 520f, 820f, 220f, 520f, 40f, 280f, 520f, 220f, 480f, 740f, 220f, 520f };
float[] ys = new float[]{ 120f, 120f, 80f, 320f, 300f, 520f, 520f, 500f, 700f, 700f, 680f, 900f, 880f };
var sb = new System.Text.StringBuilder();
for (int i = 0; i < ids.Length; i++) {
  var obj = Grasshopper.Instances.ComponentServer.EmitObject(ids[i]);
  if (obj == null) throw new System.Exception($(CA 'emit failed at ') + i.ToString());
  obj.CreateAttributes();
  obj.Attributes.Pivot = new System.Drawing.PointF(xs[i], ys[i]);
  doc.AddObject(obj, false);
  if (i > 0) sb.Append((char)44);
  sb.Append(obj.InstanceGuid.ToString());
}
doc.NewSolution(false);
return sb.ToString();
"@

$ids = $place.result -split ','
Write-Host "Placed $($ids.Count) objects"
$ids | ForEach-Object { Write-Host "  $_" }

$gWindBoxI = GuidCtor $ids[0]
$gDomInspectI = GuidCtor $ids[1]
$gPanelDomI = GuidCtor $ids[2]
$gWindCylI = GuidCtor $ids[3]
$gPanelCylI = GuidCtor $ids[4]
$gSliderI = GuidCtor $ids[5]
$gUniInI = GuidCtor $ids[6]
$gPanelBcI = GuidCtor $ids[7]
$gSolverI = GuidCtor $ids[8]
$gRunI = GuidCtor $ids[9]
$gPanelCfgI = GuidCtor $ids[10]
$gInstallI = GuidCtor $ids[11]
$gPanelInstallI = GuidCtor $ids[12]

# Inject a simple building box (20 x 15 x 40 m) into WindBox + WindCyl Geometry inputs
Write-Host 'Injecting building geometry...'
Eval @"
System.Guid[] targets = new System.Guid[]{ $gWindBoxI, $gWindCylI };
var box = new Rhino.Geometry.Box(Rhino.Geometry.Plane.WorldXY, new Rhino.Geometry.Interval(0, 20), new Rhino.Geometry.Interval(0, 15), new Rhino.Geometry.Interval(0, 40));
var brep = box.ToBrep();
for (int i = 0; i < targets.Length; i++) {
  var comp = (Grasshopper.Kernel.IGH_Component)doc.FindObject(targets[i], true);
  var p = comp.Params.Input[0];
  var pd = p.GetType().GetProperty($(CA 'PersistentData')).GetValue(p, null);
  pd.GetType().GetMethod($(CA 'Clear'), System.Type.EmptyTypes).Invoke(pd, null);
  var goo = new Grasshopper.Kernel.Types.GH_Brep(brep);
  var args = new object[]{ goo };
  var methods = pd.GetType().GetMethods();
  System.Reflection.MethodInfo append = null;
  for (int m = 0; m < methods.Length; m++) {
    if (methods[m].Name == $(CA 'Append') && methods[m].GetParameters().Length == 1) { append = methods[m]; break; }
  }
  if (append == null) throw new System.Exception($(CA 'Append not found'));
  append.Invoke(pd, args);
  p.ExpireSolution(false);
}
return $(CA 'geometry_ok');
"@ | ConvertTo-Json -Compress | Write-Host

# Wire connections + slider + panel nicknames
# Note: Panel and Number Slider are IGH_Param (not IGH_Component) -- AddSource on the param itself.
Write-Host 'Wiring...'
Eval @"
var windBox = (Grasshopper.Kernel.IGH_Component)doc.FindObject($gWindBoxI, true);
var domInspect = (Grasshopper.Kernel.IGH_Component)doc.FindObject($gDomInspectI, true);
var panelDom = (Grasshopper.Kernel.IGH_Param)doc.FindObject($gPanelDomI, true);
var windCyl = (Grasshopper.Kernel.IGH_Component)doc.FindObject($gWindCylI, true);
var panelCyl = (Grasshopper.Kernel.IGH_Param)doc.FindObject($gPanelCylI, true);
var slider = (Grasshopper.Kernel.IGH_Param)doc.FindObject($gSliderI, true);
var uniIn = (Grasshopper.Kernel.IGH_Component)doc.FindObject($gUniInI, true);
var panelBc = (Grasshopper.Kernel.IGH_Param)doc.FindObject($gPanelBcI, true);
var solver = (Grasshopper.Kernel.IGH_Component)doc.FindObject($gSolverI, true);
var run = (Grasshopper.Kernel.IGH_Component)doc.FindObject($gRunI, true);
var panelCfg = (Grasshopper.Kernel.IGH_Param)doc.FindObject($gPanelCfgI, true);
var install = (Grasshopper.Kernel.IGH_Component)doc.FindObject($gInstallI, true);
var panelInstall = (Grasshopper.Kernel.IGH_Param)doc.FindObject($gPanelInstallI, true);

domInspect.Params.Input[0].AddSource(windBox.Params.Output[0]);
panelDom.AddSource(windBox.Params.Output[2]);
panelDom.AddSource(windBox.Params.Output[3]);
panelDom.AddSource(domInspect.Params.Output[0]);
panelDom.AddSource(domInspect.Params.Output[2]);
panelDom.NickName = $(CA 'W1 Domain Check');
panelDom.Name = $(CA 'W1 Domain Check');

panelCyl.AddSource(windCyl.Params.Output[0]);
panelCyl.AddSource(windCyl.Params.Output[1]);
panelCyl.NickName = $(CA 'W2 Cylindrical Domain');
panelCyl.Name = $(CA 'W2 Cylindrical Domain');

var ns = slider as Grasshopper.Kernel.Special.GH_NumberSlider;
if (ns != null) {
  ns.NickName = $(CA 'Uinf');
  ns.Slider.Minimum = 0;
  ns.Slider.Maximum = 30;
  ns.Slider.DecimalPlaces = 1;
  ns.SetSliderValue(5.0m);
}
uniIn.Params.Input[0].AddSource(slider);
panelBc.AddSource(uniIn.Params.Output[0]);
panelBc.NickName = $(CA 'W3 Uniform Inflow');
panelBc.Name = $(CA 'W3 Uniform Inflow');

panelCfg.AddSource(solver.Params.Output[0]);
panelCfg.AddSource(run.Params.Output[0]);
panelCfg.NickName = $(CA 'W4 Solver + Run Config');
panelCfg.Name = $(CA 'W4 Solver + Run Config');

panelInstall.AddSource(install.Params.Output[0]);
panelInstall.AddSource(install.Params.Output[1]);
panelInstall.NickName = $(CA 'Engine Detect');
panelInstall.Name = $(CA 'Engine Detect');

windBox.ExpireSolution(false);
windCyl.ExpireSolution(false);
uniIn.ExpireSolution(false);
solver.ExpireSolution(false);
run.ExpireSolution(false);
install.ExpireSolution(false);
doc.NewSolution(true);
return $(CA 'wired');
"@ | ConvertTo-Json -Compress | Write-Host

Write-Host 'Solving...'
Invoke-RestMethod -Uri 'http://localhost:8765/solve' -Method Post -TimeoutSec 180 | Out-Null
Start-Sleep -Seconds 3

# Read key component statuses
Write-Host '--- component status ---'
foreach ($pair in @(
  @('WindBox', $ids[0]),
  @('DomInspect', $ids[1]),
  @('WindCyl', $ids[3]),
  @('UniIn', $ids[6]),
  @('SolverSet', $ids[8]),
  @('RunSet', $ids[9]),
  @('Install', $ids[11])
)) {
  $j = curl.exe -s --max-time 15 "http://localhost:8765/component/$($pair[1])" | ConvertFrom-Json
  $msgs = if ($j.runtimeMessages) { ($j.runtimeMessages -join ' | ') } else { '(none)' }
  Write-Host "$($pair[0]): msgs=$msgs"
  $out = curl.exe -s --max-time 15 "http://localhost:8765/component/$($pair[1])/output/0" | ConvertFrom-Json
  if ($out.branches -and $out.branches[0].items) {
    $item = $out.branches[0].items[0]
    if ($item.Length -gt 160) { $item = $item.Substring(0, 160) + '...' }
    Write-Host "  out0=$item"
  }
}

# Save demo copy under sandbox (never overwrite TestCaseOne path from agent carelessness - explicit sandbox path)
$saveFwd = ($env:LOCALAPPDATA + '\AeroGH_TestBench\backups\DemoWorkflows.gh').Replace('\', '/')
$prefix = ($env:LOCALAPPDATA + '\AeroGH_TestBench\').Replace('\', '/')
Eval @"
var path = $(CA $saveFwd);
var prefix = $(CA $prefix);
if (!path.StartsWith(prefix, System.StringComparison.OrdinalIgnoreCase)) return $(CA 'REFUSED');
var archive = new GH_IO.Serialization.GH_Archive();
var root = archive.CreateTopLevelNode($(CA 'Grasshopper Document'));
bool wrote = doc.Write(root);
bool saved = archive.WriteToFile(path, true, false);
return saved ? path : $(CA 'FAIL');
"@ | ConvertTo-Json -Compress | Write-Host

curl.exe -s --max-time 5 http://localhost:8765/components | ConvertFrom-Json | Select-Object count, documentName
Write-Host 'Done.'
