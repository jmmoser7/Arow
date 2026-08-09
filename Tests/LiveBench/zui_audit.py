"""Audit the ZUI disclosure state of every AeroGH component.

For each component: record the default (Primary-only) capsule, then drive the
real "Show all parameters" menu action and record the full set. A component
whose full set is larger than its default set but which offers no "+" zipper
has unreachable parameters, which is the failure this audit exists to catch.
"""

import System
import Grasshopper as gh
from Grasshopper.Kernel import GH_Document, GH_ParameterSide
from System.Windows.Forms import ContextMenuStrip

canvas = gh.Instances.ActiveCanvas
doc = canvas.Document
if doc is None:
    doc = GH_Document()
    canvas.Document = doc
    gh.Instances.DocumentServer.AddDocument(doc)
for existing in list(doc.Objects):
    doc.RemoveObject(existing, False)

srv = gh.Instances.ComponentServer
proxies = [p for p in srv.ObjectProxies
           if getattr(p.Desc, 'Category', '') == 'AeroGH']

IN = GH_ParameterSide.Input
OUT = GH_ParameterSide.Output


def zippers(obj):
    return {
        'inPlusAt': [i for i in range(obj.Params.Input.Count + 1)
                     if obj.CanInsertParameter(IN, i)],
        'inMinusOn': [obj.Params.Input[i].Name
                      for i in range(obj.Params.Input.Count)
                      if obj.CanRemoveParameter(IN, i)],
        'outPlusAt': [i for i in range(obj.Params.Output.Count + 1)
                      if obj.CanInsertParameter(OUT, i)],
    }


report = {}
x = 0.0
for proxy in sorted(proxies, key=lambda p: p.Desc.Name):
    try:
        obj = proxy.CreateInstance()
    except Exception:
        continue
    if not hasattr(obj, 'Params'):
        continue

    obj.CreateAttributes()
    obj.Attributes.Pivot = System.Drawing.PointF(x, 0.0)
    x += 400.0
    doc.AddObject(obj, False)

    entry = {
        'defaultIn': [p.Name for p in obj.Params.Input],
        'defaultOut': [p.Name for p in obj.Params.Output],
    }
    entry.update(zippers(obj))

    menu = ContextMenuStrip()
    obj.AppendAdditionalMenuItems(menu)
    showAll = [i for i in menu.Items if i.Text == 'Show all parameters']
    entry['hasShowAll'] = len(showAll) > 0
    if showAll:
        showAll[0].PerformClick()

    entry['fullIn'] = [p.Name for p in obj.Params.Input]
    entry['fullOut'] = [p.Name for p in obj.Params.Output]
    entry['plusAfterShowAll'] = [i for i in range(obj.Params.Input.Count + 1)
                                 if obj.CanInsertParameter(IN, i)]
    report[proxy.Desc.Name] = entry

result = report
