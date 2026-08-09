"""Screen-grab the live Grasshopper canvas zoomed onto one component.

Two things make this fiddly, both learned the hard way:

  * GetCanvasScreenBuffer renders offscreen at a fixed scale and never updates
    the GH_Canvas.ZoomFade* statics, so ZUI zippers can never appear in it.
    Only a real on-screen paint draws them, hence CopyFromScreen.
  * Viewport.Focus clamps to ZoomDefault (1.0), and ZoomFadeHigh does not leave
    zero until roughly zoom 4. Zippers therefore need the zoom set explicitly,
    followed by ComputeProjection + Invalidate + Update to force a paint.
"""

import os
import System
import Grasshopper as gh
from System.Windows.Forms import Application
from System.Drawing import Bitmap, Graphics, Point, Size, PointF
from System.Drawing.Imaging import PixelFormat

TARGET = os.environ.get('AEROGH_SHOT_TARGET', 'Wind Domain (Box)')
PATH = os.environ['AEROGH_SHOT_PATH']
ZOOM = float(os.environ.get('AEROGH_SHOT_ZOOM', '6.0'))

if os.environ.get('AEROGH_SHOT_GH'):
    bridge.open(os.environ['AEROGH_SHOT_GH'])

bridge.place_editor()
canvas = gh.Instances.ActiveCanvas
doc = canvas.Document
matches = [x for x in doc.Objects if x.Name == TARGET]
if not matches:
    raise RuntimeError('%r not in %r; document holds: %s'
                       % (TARGET, str(doc.DisplayName),
                          ', '.join(sorted(set(x.Name for x in doc.Objects)))))
obj = matches[0]

editor = gh.Instances.DocumentEditor

# Grasshopper's "Getting started" tutorial window floats over the canvas and
# lands squarely on top of the input side of the capsule.
for form in list(Application.OpenForms):
    if form is not editor and form.Visible and form.Text:
        form.Close()

# BringToFront only reorders within the owning application. Another app's window
# (the editor you launched this from) still sits on top of the pixels
# CopyFromScreen reads, so the grab has to make Grasshopper genuinely topmost.
editor.TopMost = True
editor.BringToFront()
editor.Activate()

bounds = obj.Attributes.Bounds
centre = PointF(bounds.X + bounds.Width / 2.0, bounds.Y + bounds.Height / 2.0)
vp = canvas.Viewport
vp.Zoom = ZOOM

# Setting MidPoint before the projection exists puts the component off to one
# side, so re-centre against the realised projection.
for _ in range(3):
    vp.MidPoint = centre
    vp.ComputeProjection()

canvas.Invalidate()
canvas.Update()
for _ in range(20):
    Application.DoEvents()
    System.Threading.Thread.Sleep(50)

rect = canvas.RectangleToScreen(canvas.ClientRectangle)
bmp = Bitmap(rect.Width, rect.Height, PixelFormat.Format32bppArgb)
g = Graphics.FromImage(bmp)
g.CopyFromScreen(Point(rect.X, rect.Y), Point(0, 0), Size(rect.Width, rect.Height))
g.Dispose()
bmp.Save(PATH)
bmp.Dispose()

editor.TopMost = False

result = {
    'zoom': vp.Zoom,
    'fadeHigh': gh.GUI.Canvas.GH_Canvas.ZoomFadeHigh,
    'inputs': [p.Name for p in obj.Params.Input],
}
