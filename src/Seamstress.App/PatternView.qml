import QtQuick
import QtQuick.Controls
import QtQuick.Layouts

// 2D viewport: draws the pattern pieces (or their UV layout) and forwards pointer input to the editor.
// World coordinates are centimetres with Y up; in UV mode they are texture units. With imperial units only the
// grid spacing and the read-outs change.
Item {
    id: root
    clip: true

    function tr(text) { App.languageRevision; return App.tr(text) }
    property var scene: ({ mode: "pattern", tool: "Select", pieces: [], seams: [], references: [], bounds: [-20, -20, 120, 100] })
    // The avatar's front-view outline, in centimetres: the faded body scale reference.
    property var body: []
    property real zoom: 5
    property real panX: 40
    property real panY: 40
    property string framedMode: ""
    property bool framedOnce: false
    property bool userAdjusted: false   // once the user pans or zooms, resizing no longer re-frames the view
    readonly property bool uv: scene.mode === "uv"
    readonly property color accent: palette.highlight
    // Right-click without dragging: the Edit menu. Dragging with the right button still pans.
    signal contextMenuRequested()

    // Camera gestures from Preferences: plain left belongs to the tools, modified left can pan.
    readonly property var panKeys: { App.keysRevision; return JSON.parse(App.keysJson("view.pan2d")) }
    readonly property var zoomKeys: { App.keysRevision; return JSON.parse(App.keysJson("view.zoom2d")) }
    function buttonName(button) {
        return button === Qt.LeftButton ? "MouseLeft"
             : button === Qt.MiddleButton ? "MouseMiddle"
             : button === Qt.RightButton ? "MouseRight" : ""
    }
    function mouseMatches(id, e) {
        return App.gestureMatches(id, buttonName(e.button),
                                  (e.modifiers & Qt.ControlModifier) !== 0,
                                  (e.modifiers & Qt.AltModifier) !== 0,
                                  (e.modifiers & Qt.ShiftModifier) !== 0,
                                  (e.modifiers & Qt.MetaModifier) !== 0, 0, 0)
    }
    function wheelMatches(id, e) {
        return App.gestureMatches(id, "",
                                  (e.modifiers & Qt.ControlModifier) !== 0,
                                  (e.modifiers & Qt.AltModifier) !== 0,
                                  (e.modifiers & Qt.ShiftModifier) !== 0,
                                  (e.modifiers & Qt.MetaModifier) !== 0,
                                  e.angleDelta.x, e.angleDelta.y)
    }

    function sx(x) { return x * zoom + panX }
    function sy(y) { return height - (y * zoom + panY) }
    function wx(px) { return (px - panX) / zoom }
    function wy(py) { return (height - py - panY) / zoom }
    function tolerance() { return 9 / zoom }

    // The grid gets finer as you zoom in. Each level is [spacing in cm, its name, lines per stronger line]; the
    // finest one whose squares are still at least 14 pixels wide is drawn.
    readonly property var gridLevels: App.imperial
        ? [[2.54 / 8, "1/8 in", 8], [2.54, "1 in", 12], [4 * 2.54, "4 in", 3], [12 * 2.54, "1 ft", 3], [36 * 2.54, "1 yd", 10]]
        : [[0.1, "1 mm", 10], [1, "1 cm", 10], [10, "10 cm", 10], [100, "1 m", 10], [1000, "10 m", 10]]
    function gridLevel() {
        for (const level of gridLevels) {
            if (level[0] * zoom >= 14)
                return level
        }
        return gridLevels[gridLevels.length - 1]
    }
    // Shift snaps points and pieces to the smallest squares on screen.
    Binding { target: App; property: "patternGridStep"; value: root.gridLevel()[0] }
    function lengthText(cm) { return App.imperial ? (cm / 2.54).toFixed(2) + " in" : cm.toFixed(1) + " cm" }

    // Shift keeps proportions in the drawing tools; follow the key itself so the shape reacts without a mouse move.
    Keys.onPressed: (e) => { if (e.key === Qt.Key_Shift) App.constrain = true }
    Keys.onReleased: (e) => { if (e.key === Qt.Key_Shift) App.constrain = false }

    function refresh() {
        scene = JSON.parse(App.patternScene())
        refreshBody()
        loadReferenceImages()
        // Re-frame when switching between pattern and UV space, and the first time there is something to show.
        if (scene.mode !== framedMode || (!framedOnce && scene.pieces.length > 0)) {
            framedMode = scene.mode
            framedOnce = scene.pieces.length > 0
            userAdjusted = false
            frameAll()
        }
        canvas.requestPaint()
    }

    // Reference images are loaded by the canvas itself; drawImage only paints once a URL has finished loading.
    property var loadedReferences: ({})
    function loadReferenceImages() {
        const wanted = {}
        if (!uv && App.showReferences) {
            for (const reference of scene.references || []) {
                const url = App.referenceUrl(reference.path)
                reference.url = url
                if (!reference.visible || url === "")
                    continue
                wanted[url] = true
                if (!canvas.isImageLoaded(url) && !canvas.isImageLoading(url) && !canvas.isImageError(url))
                    canvas.loadImage(url)
            }
        }
        for (const url in loadedReferences) {
            if (!wanted[url]) {
                canvas.unloadImage(url)
                delete loadedReferences[url]
            }
        }
        for (const url in wanted)
            loadedReferences[url] = true
    }

    // Adds a picture centred where the view is looking, sized to a comfortable part of the view.
    function addReferenceImage(fileUrl) {
        if (uv)
            return
        const maxWidth = Math.min(500, Math.max(10, width / zoom * 0.6))
        const maxHeight = Math.min(500, Math.max(10, height / zoom * 0.6))
        App.addReferenceImage(fileUrl, wx(width / 2), wy(height / 2), maxWidth, maxHeight)
    }

    // The four corners of a reference image in world space, clockwise from the bottom left.
    function referenceCorners(reference) {
        const radians = reference.rotation * Math.PI / 180
        const c = Math.cos(radians), s = Math.sin(radians)
        const halfWidth = reference.width / 2, halfHeight = reference.height / 2
        const corners = [[-halfWidth, -halfHeight], [halfWidth, -halfHeight], [halfWidth, halfHeight], [-halfWidth, halfHeight]]
        return corners.map(p => [reference.x + p[0] * c - p[1] * s, reference.y + p[0] * s + p[1] * c])
    }

    // Called again whenever a freshly built avatar arrives.
    function refreshBody() {
        body = JSON.parse(App.bodyOutline())
        // An empty document opens on the figure, as long as the user has not moved the view.
        if (body.length > 0 && !framedOnce && !userAdjusted)
            frameAll()
        else
            canvas.requestPaint()
    }

    function bodyBounds() {
        let b = null
        for (const loop of body) {
            for (let i = 0; i < loop.length; i += 2) {
                b = b === null ? [loop[i], loop[i + 1], loop[i], loop[i + 1]]
                               : [Math.min(b[0], loop[i]), Math.min(b[1], loop[i + 1]), Math.max(b[2], loop[i]), Math.max(b[3], loop[i + 1])]
            }
        }
        return b
    }

    function frameAll() {
        if (width <= 0 || height <= 0)
            return
        userAdjusted = false
        let b = scene.bounds
        const shown = !root.uv && App.showBodyOutline ? bodyBounds() : null
        if (shown !== null)
            b = [Math.min(b[0], shown[0]), Math.min(b[1], shown[1]), Math.max(b[2], shown[2]), Math.max(b[3], shown[3])]
        for (const reference of root.scene.references || []) {
            if (!reference.visible)
                continue
            for (const corner of root.referenceCorners(reference))
                b = [Math.min(b[0], corner[0]), Math.min(b[1], corner[1]), Math.max(b[2], corner[0]), Math.max(b[3], corner[1])]
        }
        const w = Math.max(b[2] - b[0], 1e-6), h = Math.max(b[3] - b[1], 1e-6)
        const margin = 48
        zoom = Math.min((width - 2 * margin) / w, (height - 2 * margin) / h)
        panX = (width - w * zoom) / 2 - b[0] * zoom
        panY = (height - h * zoom) / 2 - b[1] * zoom
        canvas.requestPaint()
    }

    Component.onCompleted: refresh()
    onWidthChanged: if (!userAdjusted) frameAll(); else canvas.requestPaint()
    onHeightChanged: if (!userAdjusted) frameAll(); else canvas.requestPaint()

    Connections {
        target: App
        function onSceneRevisionChanged() { Qt.callLater(root.refresh) }
        function onAvatarRevisionChanged() { root.refreshBody() }
        function onShowBodyOutlineChanged() { canvas.requestPaint() }
        function onImperialChanged() { canvas.requestPaint() }
        function onLanguageRevisionChanged() { canvas.requestPaint() }
    }

    Canvas {
        id: canvas
        anchors.fill: parent
        renderStrategy: Canvas.Cooperative
        onImageLoaded: requestPaint()

        function trace(ctx, pts, close) {
            ctx.beginPath()
            for (let i = 0; i < pts.length; i += 2) {
                if (i === 0) ctx.moveTo(root.sx(pts[i]), root.sy(pts[i + 1]))
                else ctx.lineTo(root.sx(pts[i]), root.sy(pts[i + 1]))
            }
            if (close) ctx.closePath()
        }

        // A piece's outline and its holes as one path; filling it with the even-odd rule leaves the holes open.
        function traceShape(ctx, outline, holes) {
            trace(ctx, outline, true)
            for (const hole of holes || []) {
                for (let i = 0; i < hole.length; i += 2) {
                    if (i === 0) ctx.moveTo(root.sx(hole[i]), root.sy(hole[i + 1]))
                    else ctx.lineTo(root.sx(hole[i]), root.sy(hole[i + 1]))
                }
                ctx.closePath()
            }
            ctx.fillRule = Qt.OddEvenFill
        }

        // Point halfway along a polyline, measured by length.
        function middle(pts) {
            let total = 0
            for (let i = 2; i < pts.length; i += 2)
                total += Math.hypot(pts[i] - pts[i - 2], pts[i + 1] - pts[i - 1])
            let walked = 0
            for (let i = 2; i < pts.length; i += 2) {
                const seg = Math.hypot(pts[i] - pts[i - 2], pts[i + 1] - pts[i - 1])
                if (walked + seg >= total / 2 && seg > 0) {
                    const t = (total / 2 - walked) / seg
                    return [pts[i - 2] + (pts[i] - pts[i - 2]) * t, pts[i - 1] + (pts[i + 1] - pts[i - 1]) * t]
                }
                walked += seg
            }
            return [pts[0], pts[1]]
        }

        // A length read-out: text on a dark pill at a world position, moved off it in the direction (nx, ny).
        function measure(ctx, x, y, text, nx, ny) {
            ctx.font = "bold 11px sans-serif"
            ctx.textAlign = "center"
            const w = ctx.measureText(text).width + 12
            const px = root.sx(x) + nx * (w / 2 + 5), py = root.sy(y) - ny * 15
            ctx.fillStyle = Qt.rgba(0.07, 0.07, 0.09, 0.88)
            ctx.strokeStyle = App.themeAnnotation
            ctx.lineWidth = 1
            ctx.beginPath(); ctx.roundedRect(Math.round(px - w / 2) + 0.5, Math.round(py - 9) + 0.5, w, 18, 4, 4); ctx.fill(); ctx.stroke()
            ctx.fillStyle = App.themeAnnotationFill
            ctx.fillText(text, px, py + 4)
        }

        function withAlpha(hex, alpha) {
            const c = Qt.color(hex)
            return Qt.rgba(c.r, c.g, c.b, alpha)
        }

        onPaint: {
            const ctx = getContext("2d")
            const s = root.scene
            ctx.reset()
            ctx.fillStyle = Qt.darker(palette.window, 1.25)
            ctx.fillRect(0, 0, width, height)

            if (root.uv) {
                // Texture space: the unit square filled with a checker, like the fabric texture would be.
                const cells = 16
                const size = root.zoom / cells
                for (let j = 0; j < cells; j++) {
                    for (let i = 0; i < cells; i++) {
                        ctx.fillStyle = (i + j) % 2 === 0 ? App.themeCheckerA : App.themeCheckerB
                        ctx.fillRect(root.sx(i / cells), root.sy((j + 1) / cells), size + 0.5, size + 0.5)
                    }
                }
                ctx.strokeStyle = App.themeCheckerEdge
                ctx.lineWidth = 1
                ctx.strokeRect(root.sx(0), root.sy(1), root.zoom, root.zoom)
            } else {
                // Grid with a stronger line every few squares and at the origin.
                const level = root.gridLevel()
                const step = level[0], perMajor = level[2]
                ctx.lineWidth = 1
                for (let i = Math.floor(root.wx(0) / step); i * step <= root.wx(width); i++) {
                    const x = i * step
                    ctx.strokeStyle = i === 0 ? App.themeGridAxis : (i % perMajor === 0 ? App.themeGridMajor : App.themeGridMinor)
                    ctx.beginPath(); ctx.moveTo(Math.round(root.sx(x)) + 0.5, 0); ctx.lineTo(Math.round(root.sx(x)) + 0.5, height); ctx.stroke()
                }
                for (let i = Math.floor(root.wy(height) / step); i * step <= root.wy(0); i++) {
                    const y = i * step
                    ctx.strokeStyle = i === 0 ? App.themeGridAxis : (i % perMajor === 0 ? App.themeGridMajor : App.themeGridMinor)
                    ctx.beginPath(); ctx.moveTo(0, Math.round(root.sy(y)) + 0.5); ctx.lineTo(width, Math.round(root.sy(y)) + 0.5); ctx.stroke()
                }
            }

            // The garment's symmetry axis: the dashed line linked pieces mirror across.
            if (!root.uv && s.symmetry && (s.tool === "Symmetry" || s.symmetry.mirrorNewPieces || s.symmetry.pairs.length > 0)) {
                const x = Math.round(root.sx(s.symmetry.axis)) + 0.5
                ctx.strokeStyle = root.accent
                ctx.lineWidth = 1.5
                ctx.setLineDash([8, 6])
                ctx.beginPath(); ctx.moveTo(x, 0); ctx.lineTo(x, height); ctx.stroke()
                ctx.setLineDash([])
                ctx.fillStyle = root.accent
                ctx.beginPath()
                ctx.moveTo(x, 10); ctx.lineTo(x + 7, 18); ctx.lineTo(x, 26); ctx.lineTo(x - 7, 18)
                ctx.closePath(); ctx.fill()
                ctx.font = "bold 11px sans-serif"
                ctx.textAlign = "center"
                ctx.fillText(root.tr("Symmetry axis"), x, 42)
            }

            // Reference images: on the grid but behind the avatar and the pattern.
            if (!root.uv && App.showReferences) {
                for (const reference of s.references || []) {
                    if (!reference.visible || !reference.url || !canvas.isImageLoaded(reference.url))
                        continue
                    const w = reference.width * root.zoom, h = reference.height * root.zoom
                    ctx.save()
                    ctx.globalAlpha = reference.opacity
                    ctx.translate(root.sx(reference.x), root.sy(reference.y))
                    ctx.rotate(-reference.rotation * Math.PI / 180)
                    ctx.drawImage(reference.url, -w / 2, -h / 2, w, h)
                    ctx.restore()
                }
            }

            // The avatar as a faded front view, so the size of a piece can be judged against the body.
            if (!root.uv && App.showBodyOutline && root.body.length > 0) {
                ctx.beginPath()
                for (const loop of root.body) {
                    for (let i = 0; i < loop.length; i += 2) {
                        if (i === 0) ctx.moveTo(root.sx(loop[i]), root.sy(loop[i + 1]))
                        else ctx.lineTo(root.sx(loop[i]), root.sy(loop[i + 1]))
                    }
                    ctx.closePath()
                }
                ctx.fillRule = Qt.OddEvenFill
                ctx.fillStyle = withAlpha(App.themeGhostFill, 0.25)
                ctx.fill()
                ctx.strokeStyle = withAlpha(App.themeGhostStroke, 0.4)
                ctx.lineWidth = 1
                ctx.stroke()
            }

            const showPoints = (s.tool === "EditPoints" || s.tool === "TransformPoints") && !root.uv
            for (const p of s.pieces) {
                traceShape(ctx, p.outline, p.holes)
                ctx.fillStyle = withAlpha(p.color, p.active ? (root.uv ? 0.5 : 0.62) : 0.28)
                ctx.fill()
                ctx.lineWidth = p.selected ? 2.5 : 1.3
                ctx.strokeStyle = p.selected ? root.accent : (p.active ? App.themeEdgeActive : App.themeEdgeIdle)
                ctx.stroke()
            }

            if (!root.uv) {
                // Internal lines are drawn inside the cloth; they can be sewn like an edge.
                for (const p of s.pieces) {
                    for (const line of (p.internalLines || [])) {
                        ctx.strokeStyle = line.selected ? root.accent : "#e5484d"
                        ctx.lineWidth = line.selected ? 4 : 2
                        ctx.setLineDash(line.selected ? [] : [7, 3])
                        trace(ctx, line.points, false)
                        ctx.stroke()
                        ctx.setLineDash([])
                        if (line.selected) {
                            const pts = line.points
                            ctx.fillStyle = root.accent
                            ctx.beginPath(); ctx.arc(root.sx(pts[0]), root.sy(pts[1]), 4.5, 0, Math.PI * 2); ctx.fill()
                            ctx.beginPath(); ctx.arc(root.sx(pts[pts.length - 2]), root.sy(pts[pts.length - 1]), 4.5, 0, Math.PI * 2); ctx.fill()
                        }
                    }
                }
            }

            for (const seam of s.seams) {
                ctx.strokeStyle = seam.color
                ctx.lineWidth = seam.selected ? 5 : 3
                ctx.setLineDash([])
                trace(ctx, seam.a, false); ctx.stroke()
                trace(ctx, seam.b, false); ctx.stroke()
                const ma = middle(seam.a), mb = middle(seam.b)
                ctx.lineWidth = seam.selected ? 2.5 : 1.2
                ctx.setLineDash([6, 4])
                ctx.beginPath(); ctx.moveTo(root.sx(ma[0]), root.sy(ma[1])); ctx.lineTo(root.sx(mb[0]), root.sy(mb[1])); ctx.stroke()
                ctx.setLineDash([])
                // Dots mark the two ends that get sewn to each other.
                const n = seam.b.length
                const bx = seam.reversed ? seam.b[0] : seam.b[n - 2], by = seam.reversed ? seam.b[1] : seam.b[n - 1]
                ctx.fillStyle = seam.color
                for (const end of [[seam.a[0], seam.a[1]], [bx, by]]) {
                    ctx.beginPath(); ctx.arc(root.sx(end[0]), root.sy(end[1]), seam.selected ? 6 : 4.5, 0, Math.PI * 2); ctx.fill()
                }
            }

            if (s.sewSelection) {
                // Sew box selection: the edges that Enter will pair up, highlighted along their whole length.
                ctx.strokeStyle = App.themeAnnotation
                ctx.lineWidth = 4
                ctx.setLineDash([])
                for (const edge of s.sewSelection) {
                    trace(ctx, edge, false)
                    ctx.stroke()
                }
            }

            for (const p of s.pieces) {
                if (showPoints || p.selected) {
                    for (let i = 0; i < p.points.length; i += 2) {
                        const chosen = p.selectedPoint === i / 2 || (p.selectedPoints !== undefined && p.selectedPoints.indexOf(i / 2) >= 0)
                        const r = chosen ? 5 : 3.5
                        ctx.fillStyle = chosen ? root.accent : App.themePointFill
                        ctx.strokeStyle = "#1b1c1f"
                        ctx.lineWidth = 1
                        ctx.fillRect(root.sx(p.points[i]) - r, root.sy(p.points[i + 1]) - r, 2 * r, 2 * r)
                        ctx.strokeRect(root.sx(p.points[i]) - r, root.sy(p.points[i + 1]) - r, 2 * r, 2 * r)
                    }
                }
                if (p.controls) {
                    for (const c of p.controls) {
                        ctx.strokeStyle = App.themeAnnotationDeep
                        ctx.lineWidth = 1
                        ctx.setLineDash([3, 3])
                        trace(ctx, c, false); ctx.stroke()
                        ctx.setLineDash([])
                        ctx.fillStyle = App.themeAnnotation
                        ctx.beginPath(); ctx.arc(root.sx(c[2]), root.sy(c[3]), 4.5, 0, Math.PI * 2); ctx.fill()
                    }
                }
                ctx.fillStyle = p.active ? App.themeLabelActive : App.themeLabelDim
                ctx.font = (p.selected ? "bold " : "") + "12px sans-serif"
                ctx.textAlign = "center"
                const label = root.uv ? p.name + "  ·  " + (App.imperial ? (p.density * 2.54).toFixed(1) + " px/in" : p.density.toFixed(1) + " px/cm") : p.name
                ctx.fillText(label, root.sx(p.label[0]), root.sy(p.label[1]) + 4)
            }

            if (s.inset) {
                // Inset Band preview: each band shaded, its cut line dashed, the chosen edges drawn thick; all in
                // red when the width does not work.
                const colour = s.inset.problem !== undefined ? Qt.color("#e5484d") : root.accent
                for (const band of s.inset.bands) {
                    traceShape(ctx, band.outline, band.holes)
                    ctx.fillStyle = Qt.alpha(colour, 0.35)
                    ctx.fill()
                }
                ctx.strokeStyle = colour
                ctx.lineWidth = 2
                ctx.setLineDash([6, 4])
                for (const cut of s.inset.cuts) { trace(ctx, cut, false); ctx.stroke() }
                ctx.setLineDash([])
                ctx.lineWidth = 5
                for (const edge of s.inset.edges) { trace(ctx, edge, false); ctx.stroke() }
            }
            if (s.cut) {
                // Cut: the line being drawn, with stops at both ends.
                const ax = root.sx(s.cut[0]), ay = root.sy(s.cut[1]), bx = root.sx(s.cut[2]), by = root.sy(s.cut[3])
                ctx.strokeStyle = root.accent
                ctx.lineWidth = 2
                ctx.setLineDash([7, 4])
                ctx.beginPath(); ctx.moveTo(ax, ay); ctx.lineTo(bx, by); ctx.stroke()
                ctx.setLineDash([])
                ctx.fillStyle = root.accent
                ctx.beginPath(); ctx.arc(ax, ay, 3.5, 0, Math.PI * 2); ctx.fill()
                ctx.beginPath(); ctx.arc(bx, by, 3.5, 0, Math.PI * 2); ctx.fill()
            }
            if (s.hover) {
                ctx.strokeStyle = App.themeAnnotation; ctx.lineWidth = 4
                trace(ctx, s.hover, false); ctx.stroke()
            }
            if (s.pending) {
                ctx.strokeStyle = root.accent; ctx.lineWidth = 6
                trace(ctx, s.pending, false); ctx.stroke()
            }
            if (s.draft) {
                ctx.strokeStyle = root.accent; ctx.lineWidth = 2
                ctx.setLineDash([5, 4])
                trace(ctx, s.draft, s.draftClosed); ctx.stroke()
                ctx.setLineDash([])
                ctx.fillStyle = root.accent
                for (let i = 0; i < s.draft.length; i += 2)
                    ctx.fillRect(root.sx(s.draft[i]) - 3, root.sy(s.draft[i + 1]) - 3, 6, 6)
            }
            if (s.draftMirror) {
                ctx.strokeStyle = withAlpha(root.accent, 0.65); ctx.lineWidth = 1.5
                ctx.setLineDash([5, 4])
                trace(ctx, s.draftMirror, s.draftClosed); ctx.stroke()
                ctx.setLineDash([])
            }
            if (s.marquee) {
                const x = root.sx(s.marquee[0]), y = root.sy(s.marquee[1])
                ctx.fillStyle = withAlpha(root.accent, 0.15)
                ctx.strokeStyle = root.accent; ctx.lineWidth = 1
                ctx.setLineDash([4, 3])
                ctx.fillRect(x, y, root.sx(s.marquee[2]) - x, root.sy(s.marquee[3]) - y)
                ctx.strokeRect(x + 0.5, y + 0.5, root.sx(s.marquee[2]) - x, root.sy(s.marquee[3]) - y)
                ctx.setLineDash([])
            }
            if (s.pointGizmo) {
                // Move arrows (red along X, green along Y) with a square to move freely, a ring to rotate, and
                // boxes to scale: one on each axis and a yellow one that scales evenly.
                const cx = root.sx(s.pointGizmo[0]), cy = root.sy(s.pointGizmo[1]), arrow = s.pointGizmo[2], ring = s.pointGizmo[3]
                const boxes = s.pointGizmo[4], even = s.pointGizmo[5]
                if (ring > 0) {
                    ctx.strokeStyle = "#3e7bdc"; ctx.lineWidth = 2.5
                    ctx.beginPath(); ctx.arc(cx, cy, ring, 0, Math.PI * 2); ctx.stroke()
                }
                for (const a of [["#e5484d", 1, 0], ["#46a758", 0, -1]]) {
                    if (boxes > 0) {
                        const bx = cx + a[1] * boxes, by = cy + a[2] * boxes
                        ctx.strokeStyle = a[0]; ctx.fillStyle = a[0]; ctx.lineWidth = 3
                        if (arrow === 0) { ctx.beginPath(); ctx.moveTo(cx, cy); ctx.lineTo(bx, by); ctx.stroke() }
                        ctx.fillRect(bx - 6, by - 6, 12, 12)
                        ctx.strokeStyle = "#1b1c1f"; ctx.lineWidth = 1
                        ctx.strokeRect(bx - 5.5, by - 5.5, 12, 12)
                    }
                    if (arrow === 0)
                        continue
                    const ex = cx + a[1] * arrow, ey = cy + a[2] * arrow
                    ctx.strokeStyle = a[0]; ctx.fillStyle = a[0]; ctx.lineWidth = 3
                    ctx.beginPath(); ctx.moveTo(cx, cy); ctx.lineTo(ex, ey); ctx.stroke()
                    ctx.beginPath()
                    ctx.moveTo(ex + a[1] * 10, ey + a[2] * 10)
                    ctx.lineTo(ex - a[2] * 6, ey + a[1] * 6)
                    ctx.lineTo(ex + a[2] * 6, ey - a[1] * 6)
                    ctx.closePath(); ctx.fill()
                }
                ctx.strokeStyle = "#1b1c1f"; ctx.lineWidth = 1
                if (arrow > 0) {
                    ctx.fillStyle = App.themePointFill
                    ctx.fillRect(cx - 6, cy - 6, 12, 12); ctx.strokeRect(cx - 5.5, cy - 5.5, 12, 12)
                }
                if (boxes > 0) {
                    ctx.fillStyle = App.themeAnnotation
                    ctx.fillRect(cx + even - 6, cy - even - 6, 12, 12); ctx.strokeRect(cx + even - 5.5, cy - even - 5.5, 12, 12)
                }
            }
            for (let i = 0; s.measures && i < s.measures.length; i += 5)
                measure(ctx, s.measures[i], s.measures[i + 1], root.lengthText(s.measures[i + 2]), s.measures[i + 3], s.measures[i + 4])
            for (let i = 0; s.draftMeasures && i < s.draftMeasures.length; i += 3)
                measure(ctx, s.draftMeasures[i], s.draftMeasures[i + 1], root.lengthText(s.draftMeasures[i + 2]), 0, 0)
            if (s.draftSize)
                measure(ctx, s.draftSize[0], s.draftSize[1], root.lengthText(s.draftSize[2]) + "  ×  " + root.lengthText(s.draftSize[3]), 0, 0)
            if (s.inset && s.inset.label)
                measure(ctx, s.inset.label[0], s.inset.label[1], root.lengthText(s.inset.width), 0, 0)
            if (s.ruler) {
                // Ruler: a line between the two ends with end stops, a tick every grid square and the distance.
                const ax = root.sx(s.ruler[0]), ay = root.sy(s.ruler[1]), bx = root.sx(s.ruler[2]), by = root.sy(s.ruler[3])
                const len = Math.hypot(bx - ax, by - ay)
                const ux = len > 0 ? (bx - ax) / len : 1, uy = len > 0 ? (by - ay) / len : 0
                ctx.strokeStyle = App.themeAnnotation; ctx.lineWidth = 2
                ctx.beginPath(); ctx.moveTo(ax, ay); ctx.lineTo(bx, by)
                for (const e of [[ax, ay], [bx, by]]) {
                    ctx.moveTo(e[0] - uy * 8, e[1] + ux * 8); ctx.lineTo(e[0] + uy * 8, e[1] - ux * 8)
                }
                ctx.stroke()
                const step = root.gridLevel()[0] * root.zoom
                ctx.lineWidth = 1
                ctx.beginPath()
                for (let d = step; d < len - 1 && len / step < 400; d += step) {
                    const tx = ax + ux * d, ty = ay + uy * d
                    ctx.moveTo(tx - uy * 4, ty + ux * 4); ctx.lineTo(tx + uy * 4, ty - ux * 4)
                }
                ctx.stroke()
                if (s.ruler[4] > 0) {
                    const dx = s.ruler[2] - s.ruler[0], dy = s.ruler[3] - s.ruler[1]
                    const angle = Math.atan2(dy, dx) * 180 / Math.PI
                    measure(ctx, (s.ruler[0] + s.ruler[2]) / 2, (s.ruler[1] + s.ruler[3]) / 2,
                            root.lengthText(s.ruler[4]) + "   " + angle.toFixed(0) + "°", -uy, -ux)
                }
            }

            // The selected reference image's frame and handles, above the pattern so they stay reachable.
            if (!root.uv && App.showReferences) {
                for (const reference of s.references || []) {
                    if (!reference.selected || !reference.visible)
                        continue
                    const corners = root.referenceCorners(reference)
                    ctx.strokeStyle = reference.locked ? withAlpha(root.accent, 0.45) : root.accent
                    ctx.lineWidth = 1.5
                    ctx.setLineDash([5, 4])
                    ctx.beginPath()
                    for (let i = 0; i < corners.length; i++) {
                        const x = root.sx(corners[i][0]), y = root.sy(corners[i][1])
                        if (i === 0) ctx.moveTo(x, y)
                        else ctx.lineTo(x, y)
                    }
                    ctx.closePath()
                    ctx.stroke()
                    ctx.setLineDash([])

                    if (!reference.locked) {
                        // Rotation handle on a short stalk above the top edge.
                        const radians = reference.rotation * Math.PI / 180
                        const c = Math.cos(radians), sn = Math.sin(radians)
                        const topX = reference.x - reference.height / 2 * sn
                        const topY = reference.y + reference.height / 2 * c
                        const handleX = reference.x - (reference.height / 2 + 28 / root.zoom) * sn
                        const handleY = reference.y + (reference.height / 2 + 28 / root.zoom) * c
                        ctx.strokeStyle = root.accent
                        ctx.lineWidth = 1
                        ctx.beginPath()
                        ctx.moveTo(root.sx(topX), root.sy(topY))
                        ctx.lineTo(root.sx(handleX), root.sy(handleY))
                        ctx.stroke()
                        ctx.fillStyle = App.themePointFill
                        ctx.strokeStyle = root.accent
                        ctx.lineWidth = 1.5
                        ctx.beginPath(); ctx.arc(root.sx(handleX), root.sy(handleY), 5, 0, Math.PI * 2); ctx.fill(); ctx.stroke()

                        for (const corner of corners) {
                            const x = root.sx(corner[0]), y = root.sy(corner[1])
                            ctx.fillStyle = App.themePointFill
                            ctx.strokeStyle = "#1b1c1f"
                            ctx.lineWidth = 1
                            ctx.fillRect(x - 4, y - 4, 8, 8)
                            ctx.strokeRect(x - 4, y - 4, 8, 8)
                        }
                    }
                }
            }

            if (!root.uv) {
                // Scale bar: one grid square, with its size.
                const level = root.gridLevel()
                const len = level[0] * root.zoom, x = 10.5, y = height - 12.5
                ctx.strokeStyle = App.themeOverlayText; ctx.lineWidth = 1
                ctx.beginPath()
                ctx.moveTo(x, y - 4); ctx.lineTo(x, y + 4)
                ctx.moveTo(x, y); ctx.lineTo(x + len, y)
                ctx.moveTo(x + len, y - 4); ctx.lineTo(x + len, y + 4)
                ctx.stroke()
                ctx.fillStyle = App.themeOverlayText
                ctx.font = "11px sans-serif"
                ctx.textAlign = "left"
                ctx.fillText(root.tr("1 square = %1").arg(level[1]), x + len + 8, y + 4)
            }
        }
    }

    MouseArea {
        id: mouse
        anchors.fill: parent
        acceptedButtons: Qt.LeftButton | Qt.MiddleButton | Qt.RightButton
        hoverEnabled: true
        property bool panning: false
        property bool toolDown: false
        property bool contextPress: false
        property int pressButton: 0
        property real lastX: 0
        property real lastY: 0
        property real travelled: 0
        cursorShape: panning ? Qt.ClosedHandCursor : (root.scene.tool === "Select" || root.uv ? Qt.ArrowCursor : Qt.CrossCursor)

        onPressed: (e) => {
            root.forceActiveFocus()
            App.constrain = (e.modifiers & Qt.ShiftModifier) !== 0
            if (root.mouseMatches("view.pan2d", e)) {
                panning = true
                pressButton = e.button
                lastX = e.x; lastY = e.y
                travelled = 0
            } else if (e.button === Qt.LeftButton) {
                toolDown = true
                App.pointerDown(root.wx(e.x), root.wy(e.y), root.tolerance(), (e.modifiers & Qt.ControlModifier) !== 0)
            } else if (e.button === Qt.RightButton) {
                // The right button is not bound to pan, but a click still opens the Edit menu.
                contextPress = true
                pressButton = e.button
                lastX = e.x; lastY = e.y
                travelled = 0
            }
        }
        onPositionChanged: (e) => {
            if (panning) {
                root.userAdjusted = true
                travelled += Math.abs(e.x - lastX) + Math.abs(e.y - lastY)
                root.panX += e.x - lastX
                root.panY -= e.y - lastY
                lastX = e.x; lastY = e.y
                canvas.requestPaint()
            } else if (contextPress) {
                travelled += Math.abs(e.x - lastX) + Math.abs(e.y - lastY)
                lastX = e.x; lastY = e.y
            } else {
                App.constrain = (e.modifiers & Qt.ShiftModifier) !== 0
                App.pointerMove(root.wx(e.x), root.wy(e.y), root.tolerance())
            }
            coords.text = root.uv
                ? "U " + root.wx(e.x).toFixed(3) + "   V " + root.wy(e.y).toFixed(3)
                : App.imperial ? (root.wx(e.x) / 2.54).toFixed(2) + ", " + (root.wy(e.y) / 2.54).toFixed(2) + " in"
                : root.wx(e.x).toFixed(1) + ", " + root.wy(e.y).toFixed(1) + " cm"
        }
        onReleased: (e) => {
            if (panning) {
                panning = false
                if (pressButton === Qt.RightButton && travelled < 4) {
                    if (!root.uv)
                        App.contextSelect(root.wx(e.x), root.wy(e.y))
                    root.contextMenuRequested()
                }
            } else if (contextPress) {
                contextPress = false
                if (travelled < 4) {
                    if (!root.uv)
                        App.contextSelect(root.wx(e.x), root.wy(e.y))
                    root.contextMenuRequested()
                }
            } else if (toolDown) {
                toolDown = false
                App.pointerUp(root.wx(e.x), root.wy(e.y))
            }
        }
        onDoubleClicked: (e) => {
            if (e.button === Qt.LeftButton && !root.mouseMatches("view.pan2d", e))
                App.doubleClick(root.wx(e.x), root.wy(e.y), root.tolerance(), (e.modifiers & Qt.ControlModifier) !== 0)
        }
        onWheel: (e) => {
            if (!root.wheelMatches("view.zoom2d", e))
                return
            // Zoom about the cursor so the point under it stays put.
            e.accepted = true
            root.userAdjusted = true
            const factor = Math.pow(1.0015, e.angleDelta.y)
            const cx = root.wx(e.x), cy = root.wy(e.y)
            root.zoom = Math.max(root.uv ? 20 : 0.2, Math.min(root.uv ? 20000 : 400, root.zoom * factor))
            root.panX = e.x - cx * root.zoom
            root.panY = root.height - e.y - cy * root.zoom
            canvas.requestPaint()
        }
    }

    Label {
        anchors { left: parent.left; top: parent.top; margins: 8 }
        text: root.uv ? tr("UV Layout") : tr("2D Pattern")
        font.bold: true
        opacity: 0.75
    }
    // Inset Band: the width of the bands, and Apply / Cancel, while edges are chosen.
    Pane {
        id: insetPanel
        readonly property var inset: root.scene.inset !== undefined ? root.scene.inset : ({ count: 0, pieces: 0, width: 0 })
        readonly property bool problem: inset.problem !== undefined
        readonly property real unit: App.imperial ? 2.54 : 1
        readonly property real shownWidth: inset.width / unit
        visible: !root.uv && root.scene.tool === "InsetBand" && inset.count > 0
        anchors { right: parent.right; top: parent.top; margins: 8 }
        padding: 10
        width: 250
        background: Rectangle {
            color: palette.window
            border.color: Qt.alpha(palette.windowText, 0.2)
            radius: 6
            // Clicks on the panel stay on the panel.
            MouseArea { anchors.fill: parent; acceptedButtons: Qt.AllButtons }
        }
        ColumnLayout {
            width: insetPanel.availableWidth
            spacing: 6
            Label { text: root.tr("Inset Band"); font.bold: true }
            Label {
                opacity: 0.75
                text: (insetPanel.inset.count === 1 ? root.tr("1 edge") : root.tr("%1 edges").arg(insetPanel.inset.count)) + ", "
                      + (insetPanel.inset.pieces === 1 ? root.tr("1 piece") : root.tr("%1 pieces").arg(insetPanel.inset.pieces))
            }
            RowLayout {
                Layout.fillWidth: true
                spacing: 6
                Label { text: root.tr("Width") }
                NumberField {
                    id: widthField
                    Layout.fillWidth: true
                    implicitHeight: 26
                    padding: 3
                    // The preview follows as you type or drag; Enter cuts the bands.
                    live: true
                    from: 0.05
                    decimals: 2
                    step: App.imperial ? 0.125 : 0.5
                    value: insetPanel.shownWidth
                    onEdited: (v) => { if (v > 0) App.insetWidth = v * insetPanel.unit }
                    onAccepted: App.applyInset()
                }
                Label { text: App.imperial ? "in" : "cm"; opacity: 0.6 }
            }
            Label {
                visible: insetPanel.problem
                Layout.fillWidth: true
                wrapMode: Text.WordWrap
                color: "#e5484d"
                text: insetPanel.problem ? insetPanel.inset.problem : ""
            }
            RowLayout {
                Layout.alignment: Qt.AlignRight
                spacing: 6
                Button { text: root.tr("Cancel"); onClicked: { App.cancelTool(); root.forceActiveFocus() } }
                Button { text: root.tr("Apply"); highlighted: true; enabled: !insetPanel.problem; onClicked: { App.applyInset(); root.forceActiveFocus() } }
            }
        }
    }

    // Symmetry: the vertical axis mirrored pieces share, and Link / Break for the selected pieces.
    Pane {
        id: symmetryPanel
        readonly property var sym: root.scene.symmetry !== undefined ? root.scene.symmetry : ({ axis: 0, pairs: [] })
        readonly property real unit: App.imperial ? 2.54 : 1
        readonly property var selectedIds: root.scene.pieces.filter(p => p.selected).map(p => p.id)
        readonly property bool anyLinked: selectedIds.some(id => sym.pairs.some(pair => pair[0] === id || pair[1] === id))
        readonly property bool anyUnlinked: selectedIds.some(id => !sym.pairs.some(pair => pair[0] === id || pair[1] === id))
        visible: !root.uv && root.scene.tool === "Symmetry"
        anchors { right: parent.right; top: parent.top; margins: 8 }
        padding: 10
        width: 260
        background: Rectangle {
            color: palette.window
            border.color: Qt.alpha(palette.windowText, 0.2)
            radius: 6
            MouseArea { anchors.fill: parent; acceptedButtons: Qt.AllButtons }
        }
        ColumnLayout {
            width: symmetryPanel.availableWidth
            spacing: 6
            Label { text: root.tr("Symmetry"); font.bold: true }
            RowLayout {
                Layout.fillWidth: true
                spacing: 6
                Label { text: root.tr("Axis") }
                NumberField {
                    Layout.fillWidth: true
                    implicitHeight: 26
                    padding: 3
                    live: true
                    from: -1e6
                    to: 1e6
                    decimals: 2
                    step: App.imperial ? 0.125 : 0.5
                    value: symmetryPanel.sym.axis / symmetryPanel.unit
                    onEdited: (v) => App.symmetryAxis = v * symmetryPanel.unit
                }
                Label { text: App.imperial ? "in" : "cm"; opacity: 0.6 }
            }
            CheckBox {
                Layout.fillWidth: true
                text: root.tr("Mirror new pieces")
                checked: App.mirrorNewPieces
                onToggled: App.mirrorNewPieces = checked
            }
            Label {
                Layout.fillWidth: true
                wrapMode: Text.WordWrap
                opacity: 0.75
                text: root.tr("Select a piece and link it to a mirrored copy, then edit either side with the other tools. Drag the dashed line to move the axis.")
            }
            RowLayout {
                Layout.alignment: Qt.AlignRight
                spacing: 6
                Button {
                    text: root.tr("Break Link")
                    enabled: symmetryPanel.anyLinked
                    onClicked: { App.breakSymmetry(); root.forceActiveFocus() }
                }
                Button {
                    text: root.tr("Link Selected")
                    highlighted: true
                    enabled: symmetryPanel.anyUnlinked
                    onClicked: { App.linkSymmetry(); root.forceActiveFocus() }
                }
            }
        }
    }

    Label {
        id: coords
        anchors { right: parent.right; bottom: parent.bottom; margins: 8 }
        opacity: 0.6
        font.pixelSize: 11
    }
    Label {
        anchors.centerIn: parent
        visible: root.scene.pieces.length === 0 && !root.scene.draft
        horizontalAlignment: Text.AlignHCenter
        opacity: 0.55
        text: tr("No pattern pieces yet.\nDraw one with the Polygon, Rectangle or Ellipse tool,\nor add a ready-made garment from the Garment menu.")
    }
}
