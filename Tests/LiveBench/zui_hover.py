"""Capture an AeroGH capsule at rest and with the cursor on the disclosure button.

Moving System.Windows.Forms.Cursor.Position posts a real WM_MOUSEMOVE to the
window under it, so this exercises the same RespondToMouseMove path a human
does rather than poking the attributes directly.
"""

import os
import System
import Grasshopper as gh
from Grasshopper.Kernel import GH_Document
from System.Reflection import BindingFlags
from System.Windows.Forms import Application, Cursor
from System.Drawing import Bitmap, Graphics, Point, PointF, Size
from System.Drawing.Imaging import PixelFormat

TARGET = os.environ.get('AEROGH_SHOT_TARGET', 'Solver Settings')
REST = os.environ['AEROGH_REST_PATH']
HOVER = os.environ['AEROGH_HOVER_PATH']
ZOOM = float(os.environ.get('AEROGH_SHOT_ZOOM', '12.0'))

canvas = gh.Instances.ActiveCanvas
doc = canvas.Document
if doc is None:
    doc = GH_Document()
    canvas.Document = doc
    gh.Instances.DocumentServer.AddDocument(doc)
for existing in list(doc.Objects):
    doc.RemoveObject(existing, False)

srv = gh.Instances.ComponentServer
proxy = [p for p in srv.ObjectProxies
         if getattr(p.Desc, 'Category', '') == 'AeroGH' and p.Desc.Name == TARGET][0]
obj = proxy.CreateInstance()
obj.CreateAttributes()
obj.Attributes.Pivot = System.Drawing.PointF(200.0, 200.0)
doc.AddObject(obj, False)
doc.NewSolution(True)

# Reveal a couple of inputs the same way a click on the native + zipper does, so
# the collapse button has a reason to appear alongside the expand button.
side = gh.Kernel.GH_ParameterSide.Input
revealed = 0
for _ in range(int(os.environ.get('AEROGH_REVEAL', '0'))):
    for idx in range(obj.Params.Input.Count + 1):
        if obj.CanInsertParameter(side, idx):
            obj.Params.RegisterInputParam(obj.CreateParameter(side, idx), idx)
            obj.Params.OnParametersChanged()
            obj.VariableParameterMaintenance()
            revealed += 1
            break
obj.ExpireSolution(True)
doc.NewSolution(True)

editor = gh.Instances.DocumentEditor
for form in list(Application.OpenForms):
    if form is not editor and form.Visible and form.Text:
        form.Close()
editor.TopMost = True
editor.BringToFront()
editor.Activate()

attrs = obj.Attributes
attrs.ExpireLayout()
attrs.PerformLayout()

bounds = attrs.Bounds
vp = canvas.Viewport
vp.Zoom = ZOOM
for _ in range(3):
    vp.MidPoint = PointF(bounds.X + bounds.Width / 2.0, bounds.Y + bounds.Height / 2.0)
    vp.ComputeProjection()


def settle(n=12):
    canvas.Invalidate()
    canvas.Update()
    for _ in range(n):
        Application.DoEvents()
        System.Threading.Thread.Sleep(40)


def grab(path):
    settle()
    rect = canvas.RectangleToScreen(canvas.ClientRectangle)
    bmp = Bitmap(rect.Width, rect.Height, PixelFormat.Format32bppArgb)
    g = Graphics.FromImage(bmp)
    g.CopyFromScreen(Point(rect.X, rect.Y), Point(0, 0), Size(rect.Width, rect.Height))
    g.Dispose()
    bmp.Save(path)
    bmp.Dispose()


# ContentBox is where the buttons are anchored; it is not part of the public surface.
prop = attrs.GetType().GetProperty(
    'ContentBox', BindingFlags.Instance | BindingFlags.NonPublic | BindingFlags.Public)
content = prop.GetValue(attrs, None)
expand = PointF(content.X + content.Width / 2.0, content.Y + content.Height)
collapse = PointF(content.X + content.Width / 2.0, content.Y)


def to_screen(pt):
    p = vp.ProjectPoint(pt)
    return canvas.PointToScreen(Point(int(p.X), int(p.Y)))


# Rest: cursor parked well away from the capsule.
Cursor.Position = canvas.PointToScreen(Point(40, 40))
grab(REST)

Cursor.Position = to_screen(expand)
grab(HOVER)

Cursor.Position = to_screen(collapse)
grab(os.environ['AEROGH_HOVER2_PATH'])

editor.TopMost = False

result = {
    'zoom': vp.Zoom,
    'fadeHigh': gh.GUI.Canvas.GH_Canvas.ZoomFadeHigh,
    'revealed': revealed,
    'contentBox': [content.X, content.Y, content.Width, content.Height],
    'inputs': [p.Name for p in obj.Params.Input],
}
