import QtQuick

// Automated check run with "--smoke": drives the application through the same calls the mouse and menus
// make, so a broken connection between the interface and the C# side shows up without anyone clicking.
QtObject {
    id: smoke
    property string folder: ""
    property int failures: 0

    function check(what, ok) {
        if (!ok) failures++
        App.log((ok ? "  ok    " : "  FAIL  ") + what)
    }

    function drag(x0, y0, x1, y1) {
        App.pointerDown(x0, y0, 1, false)
        for (let i = 1; i <= 8; i++)
            App.pointerMove(x0 + (x1 - x0) * i / 8, y0 + (y1 - y0) * i / 8, 1)
        App.pointerUp(x1, y1)
    }

    function scene() { return JSON.parse(App.patternScene()) }
    function selection() { return JSON.parse(App.selection()) }

    function run() {
        App.log("smoke test")
        App.newDocument()
        check("starts empty", scene().pieces.length === 0)

        // Draw two rectangles and sew them.
        App.tool = "Rectangle"
        drag(0, 0, 40, 60)
        drag(60, 0, 100, 60)
        check("two pieces drawn", scene().pieces.length === 2)
        App.tool = "Sew"
        App.pointerDown(40, 30, 1, false); App.pointerUp(40, 30)
        check("first edge pending", scene().pending !== undefined)
        App.pointerDown(60, 30, 1, false); App.pointerUp(60, 30)
        check("seam created", scene().seams.length === 1)
        // Shift in Edit Points snaps to the squares the 2D view is showing.
        check("2D grid step reaches the editor", Math.abs(App.patternGridStep - patternView.gridLevel()[0]) < 1e-6)
        check("seam selected", selection().kind === "seam")
        App.reverseSeam()
        check("seam reversed", scene().seams[0].reversed === true)

        // An internal line inside the first rectangle is saved like a piece's other geometry.
        App.tool = "InternalLine"
        App.pointerDown(10, 10, 1, false); App.pointerUp(10, 10)
        App.pointerDown(10, 50, 1, false); App.pointerUp(10, 50)
        App.confirmTool()
        check("internal line added", scene().pieces[0].internalLines.length === 1)

        // Move a piece, then undo and redo the move.
        App.tool = "Select"
        const before = scene().pieces[0].label[0]
        drag(20, 30, 10, 30)
        check("piece moved", Math.abs(scene().pieces[0].label[0] - (before - 10)) < 0.01)
        App.undo()
        check("undo restores position", Math.abs(scene().pieces[0].label[0] - before) < 0.01)
        App.redo()
        check("redo moves again", Math.abs(scene().pieces[0].label[0] - (before - 10)) < 0.01)

        // Polygon tool and point editing.
        App.tool = "Polygon"
        for (const p of [[0, 80], [30, 80], [30, 110], [0, 110]]) { App.pointerDown(p[0], p[1], 1, false); App.pointerUp(p[0], p[1]) }
        App.confirmTool()
        check("polygon piece added", scene().pieces.length === 3)
        App.tool = "EditPoints"
        App.doubleClick(15, 80, 1, false)
        check("point inserted on edge", scene().pieces[2].points.length === 10)
        drag(15, 80, 15, 70)
        check("point dragged", Math.abs(scene().pieces[2].points[3] - 70) < 0.01)
        drag(30, 95, 36, 95)
        check("edge curved", scene().pieces[2].controls.length === 1)

        // Symmetry: link the piece to a mirrored copy, then break the link and remove the copy.
        App.tool = "Symmetry"
        App.selectIn3D(scene().pieces[2].id, false)
        App.linkSymmetry()
        check("symmetry link created", scene().pieces.length === 4 && scene().symmetry !== undefined && scene().symmetry.pairs.length === 1)
        check("symmetry axis has a value", typeof scene().symmetry.axis === "number")
        App.breakSymmetry()
        check("symmetry link broken", scene().symmetry.pairs.length === 0)
        App.deleteSelection()
        check("mirror removed", scene().pieces.length === 3)

        // Mirror-new-pieces drawing: the rectangle and its copy are created and undone together.
        App.mirrorNewPieces = true
        App.tool = "Rectangle"
        drag(120, 20, 150, 50)
        check("mirror drawing creates a linked pair", scene().pieces.length === 5 && scene().symmetry.pairs.length === 1)
        App.undo()
        check("mirror drawing undoes both pieces", scene().pieces.length === 3)
        App.mirrorNewPieces = false

        // Properties.
        App.tool = "Select"
        App.pointerDown(-5, 30, 1, false); App.pointerUp(-5, 30)
        check("piece selected", selection().kind === "pieces")
        App.setPreset("Silk")
        check("preset applied", selection().physics.preset === "Silk")
        App.setPieceValue("bend", 77)
        check("physics edited", selection().physics.bend === 77 && selection().physics.preset === "Custom")
        App.setMaterialColor("#ff8800")
        check("colour changed", selection().material.color === "#ff8800")
        check("material maps available", selection().material.maps !== undefined
              && selection().material.maps.normal.name === "" && selection().material.maps.opacity.missing === false)
        const faces = selection().garment.faces
        App.setParticleDistance(1)
        check("more faces at smaller particle distance", selection().garment.faces > faces * 2)
        App.setParticleDistance(2)
        const unsubdivided = selection().garment.faces
        App.setSubdivided(true)
        check("subdivision adds faces", selection().garment.faces > unsubdivided * 3)
        App.setSubdivided(false)
        check("subdivision off restores the mesh", selection().garment.faces === unsubdivided)
        check("garment thickness starts unset", selection().garment.thickness === null)
        const garmentId = selection().garment.id
        App.setGarmentThicknessEnabled(garmentId, true)
        check("garment thickness enabled", selection().garment.thickness !== null)
        App.setGarmentThickness(garmentId, 10)
        check("garment thickness edited", Math.abs(selection().garment.thickness - 10) < 1e-4)
        const thinSource = JSON.parse(App.viewportModels()).models[0].source
        App.setGarmentThickness(garmentId, 20)
        check("thickness extrudes the displayed mesh", JSON.parse(App.viewportModels()).models[0].source !== thinSource)
        App.setGarmentThickness(garmentId, 10)
        App.setGarmentThicknessEnabled(garmentId, false)
        check("garment thickness disabled", selection().garment.thickness === null)
        App.undo()
        check("undo restores garment thickness", Math.abs(selection().garment.thickness - 10) < 1e-4)
        App.redo()
        check("redo clears garment thickness", selection().garment.thickness === null)

        // Topology, and moving a piece with the 3D handles.
        const triangles = selection().garment.faces
        App.setTopology("Quads")
        check("quad topology", selection().garment.topology === "Quads" && selection().garment.quads > 0 && selection().garment.faces < triangles)
        App.setTopology("Triangles")
        check("back to triangles", selection().garment.faces === triangles)
        App.showWire = true
        check("wire overlay", JSON.parse(App.viewportModels()).wire !== "")
        App.showWire = false
        const startX = selection().piece.posX
        check("handles appear for the selection", JSON.parse(App.viewportModels()).gizmo !== undefined)
        check("handle drag begins", App.gizmoBegin())
        App.gizmoMove(0.1, 0, 0, false); App.gizmoMove(0.25, 0, 0, false)
        App.gizmoEnd()
        check("piece moved in 3D", Math.abs(selection().piece.posX - (startX + 0.25)) < 1e-4)
        App.gizmoBegin(); App.gizmoRotate("y", 90); App.gizmoEnd()
        check("piece rotated in 3D", Math.abs(selection().piece.rotY - 90) < 0.1)
        App.undo(); App.undo()
        check("3D moves undo", Math.abs(selection().piece.posX - startX) < 1e-4 && Math.abs(selection().piece.rotY) < 0.1)
        // Scale handles: the pattern grows, as one undo step, and the handle modes switch.
        const areaBefore = selection().piece.area
        App.gizmoBeginScale(); App.gizmoScale("u", 1.4, false); App.gizmoScale("u", 2, false); App.gizmoEnd()
        check("piece scaled in 3D", Math.abs(selection().piece.area - areaBefore * 4) < areaBefore * 0.01)
        App.undo()
        check("scale undone", Math.abs(selection().piece.area - areaBefore) < areaBefore * 0.001)
        App.gizmoMode = "Scale"
        check("handle mode switches", App.gizmoMode === "Scale")
        App.gizmoMode = "Full"
        // Shift on a move arrow: the piece lands on a multiple of the snap step.
        App.gizmoBegin(); App.gizmoMove(0.133, 0, 0, true); App.gizmoEnd()
        const step = App.snapStepCm / 100, snappedX = selection().piece.posX
        check("3D move snaps to the grid", snappedX !== startX && Math.abs(snappedX / step - Math.round(snappedX / step)) < 1e-3)
        App.undo()

        // Layers.
        App.selectAll()
        App.groupSelection()
        let rows = JSON.parse(App.layers())
        check("group created", rows.filter(r => r.kind === "group").length === 1)
        App.rename(rows[0].id, "Test Garment")
        check("garment renamed", JSON.parse(App.layers())[0].name === "Test Garment")
        App.setVisible(rows[0].id, false)
        check("hidden garment leaves the 2D view", scene().pieces.length === 0)
        App.undo()
        check("undo shows it again", scene().pieces.length === 3)

        // UV view.
        App.uvMode = true
        check("uv mode", scene().mode === "uv" && scene().pieces.length === 3)
        App.uvMode = false

        // Transform Points: box-select two corners of the first rectangle and slide them along X with the arrow.
        App.tool = "TransformPoints"
        const corner = scene().pieces[0].points
        const right = Math.max(corner[0], corner[2], corner[4], corner[6]), low = Math.min(corner[1], corner[3], corner[5], corner[7])
        const high = Math.max(corner[1], corner[3], corner[5], corner[7])
        drag(right - 3, low - 3, right + 3, high + 3)
        const handles = scene().pointGizmo
        check("points box-selected", handles !== undefined && scene().pieces[0].selectedPoints.length === 2)
        // Tolerance 1 means a pixel is 1/9 cm here, so 3 cm from the centre is on the X arrow.
        drag(handles[0] + 3, handles[1], handles[0] + 8, handles[1] + 2)
        const after = scene().pieces[0].points
        check("points moved along X only", Math.abs(Math.max(after[0], after[2], after[4], after[6]) - (right + 5)) < 0.01
              && Math.abs(Math.min(after[1], after[3], after[5], after[7]) - low) < 0.01)
        App.undo()
        App.tool = "Select"

        // Shift draws a square, and the sides are measured while drawing.
        App.tool = "Rectangle"
        App.constrain = true
        App.pointerDown(200, 0, 1, false)
        App.pointerMove(230, 12, 1)
        const sides = scene().draftMeasures
        check("shift draws a square", sides && sides.length === 6 && Math.abs(sides[2] - 30) < 0.01 && Math.abs(sides[5] - 30) < 0.01)
        App.constrain = false
        check("releasing shift frees the shape", Math.abs(scene().draftMeasures[5] - 12) < 0.01)
        App.cancelTool()
        App.tool = "Select"
        check("version reported", /^\d+\.\d+\.\d+/.test(App.version))

        // Double-clicking a piece selects all of its points, in Transform Points.
        const shape = scene().pieces[1]
        App.doubleClick(shape.label[0] + 3, shape.label[1] + 3, 1, false)
        check("double-click selects every point of the piece", App.tool === "TransformPoints"
              && scene().pieces[1].selectedPoints !== undefined && scene().pieces[1].selectedPoints.length === shape.points.length / 2)
        App.tool = "Select"

        // Ruler in 2D: both ends catch on opposite corners of the second rectangle, 40 × 60.
        App.tool = "Ruler"
        const box = scene().pieces[1].points
        drag(box[0] + 0.4, box[1] - 0.3, box[4] - 0.3, box[5] + 0.4)
        const ruler = scene().ruler
        check("2D ruler measures between corners", ruler !== undefined && Math.abs(ruler[4] - Math.hypot(40, 60)) < 0.01)
        App.pointerDown(100, 100, 1, false); App.pointerUp(100, 100)
        check("a click clears the ruler", scene().ruler === undefined)
        App.tool = "Select"

        // Inset Band: the top of the first rectangle, 5 cm wide. Its right side is sewn to the second rectangle,
        // so that seam is split and the second rectangle gets a point where the band ends.
        App.tool = "InsetBand"
        const piecesBefore = scene().pieces.length, seamsBefore = scene().seams.length
        App.pointerDown(20, 60, 1, false); App.pointerUp(20, 60)
        App.insetWidth = 5
        const inset = scene().inset
        check("inset band previewed", inset !== undefined && inset.count === 1 && inset.bands.length === 1
              && inset.cuts.length === 1 && inset.problem === undefined)
        App.insetWidth = 80
        check("too wide a band is refused", scene().inset.problem !== undefined)
        App.insetWidth = 5
        App.confirmTool()
        check("inset band cut", scene().pieces.length === piecesBefore + 1 && scene().seams.length === seamsBefore + 2
              && App.undoText === "Undo Inset band" && scene().inset.count === 0)
        App.undo()
        check("inset band undone", scene().pieces.length === piecesBefore && scene().seams.length === seamsBefore)
        App.tool = "Select"

        // Orthographic 3D view and the right-click menu.
        viewport.orthographic = true
        check("orthographic camera", viewport.activeCamera !== null && viewport.magnification > 0)
        viewport.orthographic = false
        // Dolly Zoom is a smooth camera move: distance changes while the field of view stays fixed.
        const dollyDistance = viewport.distance
        viewport.zoomBy(120)
        check("dolly zoom moves the camera", viewport.distance < dollyDistance
              && Math.abs(viewport.fieldOfView - 35) < 1e-9)
        const dollyCloser = viewport.distance
        viewport.zoomBy(-120)
        check("dolly zoom moves back", viewport.distance > dollyCloser
              && Math.abs(viewport.fieldOfView - 35) < 1e-9)
        viewport.setView(0, -5)
        check("dolly zoom resets", Math.abs(viewport.distance - 3.2) < 1e-9)
        App.selectIn3D("", false)
        App.contextSelect(shape.label[0], shape.label[1])
        check("right-click selects the piece under it", selection().kind === "pieces")
        contextMenu.popup()
        check("context menu opens", contextMenu.visible)
        contextMenu.close()

        // Normals: shown in the 3D view, inverted from Properties as one undo step.
        viewport.showNormals = true
        check("normal direction shown", viewport.showNormals)
        viewport.showNormals = false
        check("normals start as drawn", selection().piece.flippedNormals === 0)
        App.invertNormals()
        check("invert normals", selection().piece.flippedNormals === selection().piece.count && App.undoText === "Undo Invert normals")
        App.undo()
        check("invert normals undone", selection().piece.flippedNormals === 0)

        // Cut Hole: a small rectangle drawn on the second one, both selected, cut from the right-click menu.
        App.tool = "Rectangle"
        drag(70, 20, 90, 40)
        App.tool = "Select"
        App.pointerDown(80, 30, 1, false); App.pointerUp(80, 30)
        App.pointerDown(65, 10, 1, true); App.pointerUp(65, 10)
        check("pieces to cut selected", selection().kind === "pieces" && selection().count === 2)
        let cutItem = null
        for (let i = 0; i < contextMenu.count; i++) {
            if (contextMenu.itemAt(i) && contextMenu.itemAt(i).text === "Cut Hole")
                cutItem = contextMenu.itemAt(i)
        }
        check("context menu offers Cut Hole", cutItem !== null)
        cutItem.triggered()
        const holed = scene().pieces.filter(p => p.holes !== undefined)
        check("hole cut", holed.length === 1 && holed[0].holes[0].length === 8 && scene().pieces.length === 5
              && App.undoText === "Undo Cut hole" && selection().count === 1)
        check("hole points shown for editing", holed[0].points.length === 16)

        // Pinning: the brush exposes the cloth vertices, pins them, and Unpin All removes them again.
        const pinPiece = selection().piece
        const pinData = JSON.parse(App.pinVertices(pinPiece.id))
        const pinCount = pinData.length / 6
        check("pin brush lists mesh vertices", pinData.length > 0 && pinData.length % 6 === 0)
        App.pinBrush = true
        check("pin brush on", App.pinBrush)
        check("pin brush turns wireframe on", viewport.wireframe)
        App.pinClick(pinPiece.id, pinData[0], pinData[1], pinData[2], false)
        check("pin click selects the nearest vertex", App.pinSelectionCount === 1)
        App.pinClick(pinPiece.id, pinData[0], pinData[1], pinData[2], true)
        check("shift-click removes it again", App.pinSelectionCount === 0)
        const boxed = viewport.pinBoxSelect(pinPiece.id, -100000, -100000, 100000, 100000)
        check("QML box selection projects vertices", boxed > 0 && boxed <= pinCount && App.pinSelectionCount === boxed)
        const allBoxed = viewport.pinBoxSelectAll(-100000, -100000, 100000, 100000, false)
        check("box selection starts outside the garment", allBoxed > 0 && App.pinSelectionCount === allBoxed)
        App.pinClick(pinPiece.id, pinData[0], pinData[1], pinData[2], false)
        const added = viewport.pinBoxSelectAll(-100000, -100000, 100000, 100000, true)
        check("shift-box adds to the earlier selection", added > 0 && App.pinSelectionCount > 1)
        const everyVertex = Array.from({ length: pinCount }, (_, i) => i).join(",")
        App.pinBoxSelect(pinPiece.id, everyVertex, false)
        check("vertices selected with the brush", App.pinSelectionCount === pinCount)
        const selectedOverlay = JSON.parse(App.viewportModels())
        check("brush selection highlighted", selectedOverlay.pinSelection !== "")
        App.pinSelectedVertices()
        check("all vertices pinned", App.pinSelectionCount === 0 && App.undoText.indexOf("Pin") >= 0)
        const pinnedOverlay = JSON.parse(App.viewportModels())
        check("pinned vertices highlighted", pinnedOverlay.pins !== "" && pinnedOverlay.pinSelection === "")
        App.undo()
        check("pins undone", JSON.parse(App.viewportModels()).pins === "")
        App.redo()
        check("pins redone", JSON.parse(App.viewportModels()).pins !== "")
        App.unpinAll()
        check("unpin all", JSON.parse(App.viewportModels()).pins === "")
        viewport.pinMenuRequested()
        check("pin menu opens", pinMenu.visible)
        pinMenu.close()
        App.pinBrush = false
        check("pin brush off", !App.pinBrush)
        check("pin brush turns wireframe off", !viewport.wireframe)

        // Send to MakeHuman suggests the garment's name and says where the asset would go (nothing is written here).
        check("send dialog suggests the garment name", App.activeGarmentName() !== "")
        const info = JSON.parse(App.makeHumanAssetInfo("Summer Skirt/v2"))
        check("send dialog names the asset folder", info.folder === "" || /summer_skirt_v2$/.test(info.folder))
        check("licences offered", App.makeHumanLicenses().split("|").indexOf("CC-BY") >= 0 && App.settingMakeHumanLicense !== "")
        // It lists every garment with its z_depth (50 unless changed), and a change is saved with the garment.
        const mhGarments = JSON.parse(App.makeHumanGarmentsJson())
        check("send dialog lists the garments", mhGarments.length > 0 && mhGarments.every(g => g.id !== "" && g.zDepth === 50))
        App.setMakeHumanZDepth(mhGarments[0].id, 65)
        check("z_depth is changed per garment", JSON.parse(App.makeHumanGarmentsJson())[0].zDepth === 65)
        App.undo()
        check("z_depth change undoes", JSON.parse(App.makeHumanGarmentsJson())[0].zDepth === 50)

        // Languages offered in Preferences, and the texts of the one in use.
        const languages = JSON.parse(App.languagesJson())
        check("languages offered", languages.length === 6 && languages.some(l => l.code === "ja") && App.settingLanguage === languages[0].code)
        check("interface texts", window.tr("Simulate") === "Simulate" && window.tr("view|Front") === "Front")
        // Switching (for this run only) re-reads the texts on both sides; the menus and panels follow through tr().
        App.showLanguage("fr")
        check("language switch", window.tr("Simulate") === "Simuler" && App.undoText.indexOf("Annuler") === 0
              && JSON.parse(App.keyBindingsJson())[0].group === "Fichier" && window.title.indexOf("Sans titre") >= 0 === !App.hasFile)
        App.showLanguage("en")
        check("language switched back", window.tr("Simulate") === "Simulate" && App.undoText.indexOf("Undo") === 0)

        // Keyboard shortcuts come from the registry, and a key on two commands is reported.
        const bindings = JSON.parse(App.keyBindingsJson())
        check("shortcut registry", bindings.length > 40 && App.keyText("tool.ruler") !== "" && bindings.every(b => window.commands[b.id] !== undefined))
        check("shortcut conflicts reported", JSON.parse(App.keyConflicts(JSON.stringify({ "tool.select": ["M"], "tool.ruler": ["m"] }))).length === 1)
        check("view gestures registered", bindings.some(b => b.id === "view.orbit" && b.mouse && !b.keyboard && b.scope === "3D")
              && bindings.some(b => b.id === "view.pan2d" && b.mouse && b.scope === "2D")
              && bindings.some(b => b.id === "view.zoom3d" && b.wheel && b.scope === "3D")
              && bindings.some(b => b.id === "view.dolly3d" && b.mouse && b.wheel && b.scope === "3D"))
        check("global mouse shortcut registry", Array.isArray(JSON.parse(App.globalMouseButtonsJson())))
        // Opening the Keyboard page creates every row, including the mouse and wheel gestures.
        preferences.openPage("Keyboard")
        check("keyboard page builds", preferences.keyboardRowCount > 40 && !preferences.recording)
        preferences.close()

        // Templates, a second garment and per-garment simulation.
        App.addTemplate("Skirt")
        rows = JSON.parse(App.layers())
        const garments = rows.filter(r => r.kind === "garment")
        check("second garment added and active", garments.length === 2 && garments[1].active)
        App.toggleSimulation()
    }

    // Runs after the simulation had a moment to work.
    function finish() {
        App.tick()
        check("simulation running", App.simulating)
        check("only the skirt is simulated", JSON.parse(App.layers()).filter(r => r.kind === "garment" && r.simulating).length === 1)
        App.toggleSimulation()
        check("simulation stopped", !App.simulating)
        App.selectAll()
        check("skirt draped", selection().piece.draped === true)

        // Pinching with no simulation running starts one for that garment.
        const skirtPiece = JSON.parse(App.layers()).filter(r => r.kind === "piece" && r.name === "Skirt Front")[0].id
        check("pinch takes hold", App.pinchBegin(skirtPiece, 0, 0.45, 0.16))
        check("pinch runs the simulation", App.simulating)
        App.pinchMove(0, 0.5, 0.3)
        App.pinchEnd()
        App.toggleSimulation()
        check("pinch is one undo step", App.undoText === "Undo Pinch cloth")
        App.selectLayer(JSON.parse(App.layers())[0].id, false)
        check("other garment untouched", selection().piece.draped === false)

        const base = folder + "/smoke"
        check("save", App.saveAs(base + ".garment.json") && !App.dirty)
        check("export obj", App.exportTo("obj", base + ".obj", true, false))
        check("export glb", App.exportTo("gltf", base + ".glb", true, false))
        check("export fbx", App.exportTo("fbx", base + ".fbx", true, true))
        check("export godot", App.exportToEngine("godot", folder + "/godot", true, false))
        check("export o3de", App.exportToEngine("o3de", folder + "/o3de", true, false))
        check("export unity", App.exportToEngine("unity", folder + "/smoke.unitypackage", true, false))
        check("export unreal", App.exportToEngine("unreal", folder + "/unreal", true, false))
        App.newDocument()
        check("reopen", App.open(base + ".garment.json") && scene().pieces.length === 7)
        check("reopened with its hole", scene().pieces.filter(p => p.holes !== undefined).length === 1)
        check("viewport lists the pieces", JSON.parse(App.viewportModels()).models.length === 7)
        // The faded front view of the avatar in the 2D view, and its switch under View.
        check("2D avatar outline", JSON.parse(App.bodyOutline()).length === 1 && JSON.parse(App.bodyOutline())[0].length > 6)
        App.showBodyOutline = false
        check("2D avatar switched off", !App.showBodyOutline)
        App.showBodyOutline = true
        // Appearance: a theme applies the moment it is previewed, Revert puts the saved one back, and a theme
        // written to a file loads again as the custom theme.
        const themeBefore = App.themeChoice
        App.previewTheme("light")
        check("theme applied live", App.themeChoice === "light" && App.themeWindow === "#f0f1f3" && App.themeViewerBg === "#e9ebee")
        App.saveThemeFile(folder + "/smoke-theme.json")
        App.previewTheme("default")
        App.loadThemeFile(folder + "/smoke-theme.json")
        check("custom theme from a file", App.themeChoice === "custom" && App.hasCustomTheme && App.themeViewerBg === "#e9ebee")
        App.revertTheme()
        check("theme put back", App.themeChoice === themeBefore)
        App.setAvatarShape("gender", 0.9)
        check("avatar body setting stored", Math.abs(JSON.parse(App.avatarShape()).gender - 0.9) < 1e-6)
        App.resetAvatarShape()
        check("avatar body reset", JSON.parse(App.avatarShape()).gender === 0.5)
        App.addCollisionForm("Sphere")
        let forms = JSON.parse(App.collisionForms())
        check("collision form added", forms.length === 1 && forms[0].selected && forms[0].shape === "Sphere")
        const formId = forms[0].id
        const startX = forms[0].x
        const startSize = forms[0].sx
        check("collision form gizmo begins", App.gizmoBegin())
        App.gizmoMove(0.1, 0, 0, false)
        App.gizmoEnd()
        forms = JSON.parse(App.collisionForms())
        check("collision form moved with gizmo", Math.abs(forms[0].x - (startX + 0.1)) < 1e-4)
        check("collision form scale begins", App.gizmoBeginScale())
        App.gizmoScale("u", 2, false)
        App.gizmoEnd()
        forms = JSON.parse(App.collisionForms())
        check("collision form scaled with gizmo", Math.abs(forms[0].sx - startSize * 2) < 1e-4)
        App.updateCollisionForm(formId, "Test form", 0, 1, 0, 0, 0, 0, 0.2, 0.2, 0.2, 40, "", true, false)
        forms = JSON.parse(App.collisionForms())
        check("collision form edited", forms[0].name === "Test form" && Math.abs(forms[0].sx - 0.2) < 1e-6 && !forms[0].collides)
        App.selectCollider(formId)
        check("collision form selected", JSON.parse(App.selection()).kind === "collider")
        App.deleteCollisionForm(formId)
        check("collision form deleted", JSON.parse(App.collisionForms()).length === 0)
        App.setGarmentInflation(50)
        check("garment inflation set", JSON.parse(App.selection()).garment.inflation === 50)
        App.setGarmentInflation(0)
        check("garment inflation cleared", JSON.parse(App.selection()).garment.inflation === 0)
        App.log(failures === 0 ? "smoke test passed" : "smoke test FAILED: " + failures)
    }
}
