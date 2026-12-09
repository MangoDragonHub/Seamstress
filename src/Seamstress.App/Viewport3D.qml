import QtQuick
import QtQuick.Controls
import QtQuick.Layouts
import QtQuick3D
import QtQuick3D.Helpers

// 3D viewport: shows the avatar and every visible piece. Geometry comes from mesh files the C# side keeps
// up to date; this item only swaps the files it displays and handles the camera.
Item {
    id: root
    clip: true

    function tr(text) { App.languageRevision; return App.tr(text) }
    property string displayMode: "shaded"   // "shaded" or "checker"
    property bool wireframe: false
    onWireframeChanged: App.showWire = wireframe
    property string wireSource: ""
    property bool hasGizmo: false
    property vector3d gizmoOrigin: Qt.vector3d(0, 0, 0)
    property bool showGizmo: true
    // Distance of the scale boxes from the handle centre, in handle units (an arrow is 1 long).
    readonly property real scaleReach: App.gizmoMode === "Full" ? 1.2 : 0.85
    property bool pinchMode: false
    readonly property bool colliderPicking: !App.simulating && !root.pinchMode && !root.ripMode && !App.pinBrush && !root.measuring
    readonly property real pinchRadiusCm: App.pinchRadiusCm
    onPinchModeChanged: {
        if (pinchMode) {
            if (App.pinBrush) App.pinBrush = false
            ripMode = false
        } else {
            mouse.pinchRingVisible = false
            pinchCanvas.requestPaint()
        }
    }
    property bool ripMode: false
    onRipModeChanged: {
        if (ripMode) {
            pinchMode = false
            if (App.pinBrush) App.pinBrush = false
        }
    }
    property bool showAvatar: true
    property bool showThreads: true
    // Normal direction: each face's front (the side its normal points to) blue, its back red.
    property bool showNormals: false
    property string avatarSource: ""
    property string threadSource: ""
    property string pinSource: ""
    property string pinSelectionSource: ""

    property real yaw: 25
    property real pitch: -8
    property real distance: 3.2
    readonly property real minDistance: 0.25
    readonly property real maxDistance: 25
    property vector3d target: Qt.vector3d(0, 0.95, 0)

    // Orthographic: no perspective, so sizes can be compared across the garment. It frames the same area the
    // perspective camera sees at the orbit centre, so switching keeps the garment where it was.
    property bool orthographic: false
    // The perspective field of view. It stays fixed: Dolly Zoom and normal zoom both move the camera only.
    readonly property real fieldOfView: 35
    readonly property real magnification: Math.max(1, view.height) / Math.max(1e-6, 2 * distance * Math.tan(fieldOfView * Math.PI / 360))
    readonly property var activeCamera: orthographic ? orthoCamera : camera

    // Right-click without dragging: the Edit menu, or the Pin menu while the pin brush is on.
    signal contextMenuRequested()
    signal pinMenuRequested()

    // Ruler (the Ruler tool): two points on the cloth or the avatar, in metres. With only the first end placed,
    // the second follows the pointer until the next click.
    readonly property bool measuring: App.tool === "Ruler" && !App.uvMode
    property bool rulerPlaced: false
    property bool rulerOpen: false
    property vector3d rulerA: Qt.vector3d(0, 0, 0)
    property vector3d rulerB: Qt.vector3d(0, 0, 0)
    function clearRuler() { rulerPlaced = false; rulerOpen = false; rulerCanvas.requestPaint() }
    onMeasuringChanged: if (!measuring) clearRuler()
    function rulerText() {
        const cm = rulerA.minus(rulerB).length() * 100
        return App.imperial ? (cm / 2.54).toFixed(2) + " in" : cm.toFixed(1) + " cm"
    }

    // Mirrored brush guides: every enabled axis combination except the original point.
    readonly property color pinchMirrorStroke: Qt.alpha(App.themeOverlayText, 0.9)
    readonly property color pinchMirrorFill: Qt.alpha(App.themeOverlayText, 0.05)
    function pinchMirrorPoints(centre, planeY) {
        if (!App.pinchSymmetry)
            return []
        const axes = []
        if (App.pinchSymmetryX) axes.push("x")
        if (App.pinchSymmetryY) axes.push("y")
        if (App.pinchSymmetryZ) axes.push("z")
        if (axes.length === 0)
            return []
        const points = []
        function add(index, mask) {
            if (index === axes.length) {
                if (mask.length === 0)
                    return
                points.push(Qt.vector3d(mask.includes("x") ? -centre.x : centre.x,
                                        mask.includes("y") ? 2 * planeY - centre.y : centre.y,
                                        mask.includes("z") ? -centre.z : centre.z))
                return
            }
            add(index + 1, mask)
            add(index + 1, mask + axes[index])
        }
        add(0, "")
        return points
    }
    function pinchMirrorPlane(pieceId) {
        return App.pinchSymmetry && App.pinchSymmetryY ? App.pinchMirrorPlaneY(pieceId) : 0
    }

    ListModel { id: pieceModel }
    ListModel { id: colliderModel }

    function refresh() {
        const data = JSON.parse(App.viewportModels())
        avatarSource = data.avatar
        threadSource = data.seams
        wireSource = data.wire
        pinSource = data.pins
        pinSelectionSource = data.pinSelection
        hasGizmo = data.gizmo !== undefined
        if (hasGizmo)
            gizmoOrigin = Qt.vector3d(data.gizmo[0], data.gizmo[1], data.gizmo[2])
        colliderModel.clear()
        for (const c of (data.colliders || []))
            colliderModel.append({ cid: c.id, shape: c.shape, ghostVisible: c.visible, selected: c.selected,
                                   px: c.x, py: c.y, pz: c.z,
                                   qw: c.qw, qx: c.qx, qy: c.qy, qz: c.qz,
                                   sx: c.sx, sy: c.sy, sz: c.sz })
        const wanted = data.models
        // Update rows in place so unchanged pieces keep their GPU buffers.
        for (let i = pieceModel.count - 1; i >= 0; i--) {
            if (!wanted.some(m => m.id === pieceModel.get(i).pid))
                pieceModel.remove(i)
        }
        for (const m of wanted) {
            const row = { pid: m.id, meshUrl: m.source, tint: m.color, tex: m.texture, rep: m.repeat,
                          rough: m.roughness, metal: m.metallic, alpha: m.opacity, sel: m.selected,
                          normalTex: m.normalMap, roughTex: m.roughnessMap, metalTex: m.metallicMap,
                          opacityTex: m.opacityMap, baseAlpha: m.baseAlpha, opacityAlpha: m.opacityAlpha }
            let found = false
            for (let i = 0; i < pieceModel.count; i++) {
                if (pieceModel.get(i).pid === m.id) {
                    pieceModel.set(i, row)
                    found = true
                    break
                }
            }
            if (!found)
                pieceModel.append(row)
        }
    }

    // Vertices of one piece inside a screen rectangle, seen from the front only.
    function pinBoxVertices(pieceId, x0, y0, x1, y1) {
        if (pieceId === "")
            return []
        const data = JSON.parse(App.pinVertices(pieceId))
        const minX = Math.min(x0, x1), maxX = Math.max(x0, x1)
        const minY = Math.min(y0, y1), maxY = Math.max(y0, y1)
        const facing = root.activeCamera.forward
        const picked = []
        for (let i = 0; i + 5 < data.length; i += 6) {
            const normal = Qt.vector3d(data[i + 3], data[i + 4], data[i + 5])
            if (normal.dotProduct(facing) >= 0)
                continue
            const point = view.mapFrom3DScene(Qt.vector3d(data[i], data[i + 1], data[i + 2]))
            if (point.x >= minX && point.x <= maxX && point.y >= minY && point.y <= maxY)
                picked.push(i / 6)
        }
        return picked
    }

    // Box selection covers every visible piece, so it can start on empty space; Shift keeps the old selection.
    function pinBoxSelectAll(x0, y0, x1, y1, additive) {
        if (!App.pinBrush)
            return 0
        if (!additive)
            App.clearPinSelection()
        let total = 0
        const models = JSON.parse(App.viewportModels()).models
        for (const model of models) {
            const picked = pinBoxVertices(model.id, x0, y0, x1, y1)
            if (picked.length === 0)
                continue
            App.pinBoxSelect(model.id, picked.join(","), true)
            total += picked.length
        }
        return total
    }

    function pinBoxSelect(pieceId, x0, y0, x1, y1) {
        if (!App.pinBrush)
            return 0
        const picked = pinBoxVertices(pieceId, x0, y0, x1, y1)
        App.pinBoxSelect(pieceId, picked.join(","), false)
        return picked.length
    }

    function setView(newYaw, newPitch) {
        yaw = newYaw
        pitch = newPitch
        target = Qt.vector3d(0, 0.95, 0)
        distance = 3.2
    }

    // Move the camera along its optical axis. Both normal zoom and Dolly Zoom use this; Dolly Zoom is simply the
    // smooth, drag-driven way to do it.
    function zoomBy(deltaY) {
        distance = Math.max(minDistance, Math.min(maxDistance, distance * Math.pow(0.999, deltaY)))
    }

    // The camera gestures set in Preferences, read again when the keys change. Mouse gestures use "MouseLeft",
    // "MouseMiddle" or "MouseRight" with modifiers; zoom uses "Wheel", "WheelUp" or "WheelDown". Plain left is
    // never a camera gesture, so it always belongs to the tools.
    readonly property var orbitKeys: { App.keysRevision; return JSON.parse(App.keysJson("view.orbit")) }
    readonly property var panKeys: { App.keysRevision; return JSON.parse(App.keysJson("view.pan3d")) }
    readonly property var zoomKeys: { App.keysRevision; return JSON.parse(App.keysJson("view.zoom3d")) }
    readonly property var dollyKeys: { App.keysRevision; return JSON.parse(App.keysJson("view.dolly3d")) }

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

    // A gesture in words, for the hint line: "Ctrl-drag" for the default, "drag with middle button" for a plain
    // middle-drag, or the wheel name as written.
    function gestureWords(gesture) {
        if (gesture.split("+").pop().startsWith("Wheel"))
            return gesture
        const parts = gesture.split("+")
        const main = parts.pop()
        const mods = parts.map(m => m === "Shift" ? tr("Shift") : m)
        if (main === "MouseLeft")
            // The left button is the one everything drags with, so the modifiers say it all ("Ctrl-drag").
            return mods.length > 0 ? tr("%1-drag").arg(mods.join("+")) : tr("drag with %1").arg(tr("3d|left button"))
        const button = main === "MouseMiddle" ? tr("3d|middle button") : main === "MouseRight" ? tr("3d|right button") : main
        return tr("drag with %1").arg(mods.length > 0 ? mods.join("+") + "+" + button : button)
    }
    function orbitWords() {
        return orbitKeys.length > 0 ? gestureWords(orbitKeys[0]) : "—"
    }
    // The pan drags that still work here: left-button drags are left out where a tool keeps them for itself.
    function panWords(allowLeft) {
        const words = []
        for (const gesture of panKeys) {
            if (!allowLeft && gesture.split("+").pop() === "MouseLeft")
                continue
            words.push(gestureWords(gesture))
        }
        return words.length > 0 ? words.join(" / ") : "—"
    }
    function zoomWords() {
        return zoomKeys.length > 0 ? gestureWords(zoomKeys[0]) : "—"
    }
    function dollyWords() {
        return dollyKeys.length > 0 ? gestureWords(dollyKeys[0]) : "—"
    }

    Component.onCompleted: {
        if (App.startupView.indexOf("checker") >= 0) displayMode = "checker"
        if (App.startupView.indexOf("wire") >= 0) wireframe = true
        if (App.startupView.indexOf("pinch") >= 0) pinchMode = true
        if (App.startupView.indexOf("rip") >= 0) ripMode = true
        if (App.startupView.indexOf("ortho") >= 0) orthographic = true
        if (App.startupView.indexOf("normals") >= 0) showNormals = true
        if (App.startupView.indexOf("ruler") >= 0) {
            // For documentation screenshots: across the shoulders of the mannequin.
            rulerA = Qt.vector3d(-0.19, 1.42, 0.02)
            rulerB = Qt.vector3d(0.19, 1.42, 0.02)
            rulerPlaced = true
        }
        refresh()
    }
    Connections {
        target: App
        function onViewportRevisionChanged() { Qt.callLater(root.refresh) }
        function onPinBrushChanged() {
            if (App.pinBrush) {
                root.pinchMode = false
                root.ripMode = false
                root.clearRuler()
                root.wireframe = true
            } else {
                root.wireframe = false
            }
        }
    }

    View3D {
        id: view
        anchors.fill: parent
        camera: root.activeCamera

        environment: SceneEnvironment {
            clearColor: App.themeViewerBg
            backgroundMode: SceneEnvironment.Color
            antialiasingMode: SceneEnvironment.MSAA
            antialiasingQuality: SceneEnvironment.High
            // Ground: a grid that fades with distance; 10 cm (4 in with imperial units) unless changed in Preferences.
            InfiniteGrid {
                gridInterval: App.gridSizeCm / 100
                gridAxes: false
            }
        }

        Node {
            id: pivot
            position: root.target
            eulerRotation: Qt.vector3d(root.pitch, root.yaw, 0)
            PerspectiveCamera {
                id: camera
                z: root.distance
                clipNear: 0.02
                clipFar: 80
                fieldOfView: root.fieldOfView
            }
            OrthographicCamera {
                id: orthoCamera
                z: 20
                clipNear: 0.02
                clipFar: 80
                horizontalMagnification: root.magnification
                verticalMagnification: root.magnification
            }
        }

        DirectionalLight { eulerRotation: Qt.vector3d(-35, 30, 0); brightness: 1.1; ambientColor: Qt.rgba(0.28, 0.28, 0.30, 1) }
        DirectionalLight { eulerRotation: Qt.vector3d(-20, -140, 0); brightness: 0.55 }
        DirectionalLight { eulerRotation: Qt.vector3d(60, 180, 0); brightness: 0.25 }

        Model {
            visible: root.showAvatar && root.avatarSource !== ""
            pickable: true      // for the ruler
            source: root.avatarSource
            materials: PrincipledMaterial { baseColor: "#b8aaa0"; roughness: 0.75 }
        }

        Repeater3D {
            model: pieceModel
            delegate: Model {
                id: pieceItem
                required property string pid
                required property string meshUrl
                required property string tint
                required property string tex
                required property real rep
                required property real rough
                required property real metal
                required property real alpha
                required property bool sel
                required property string normalTex
                required property string roughTex
                required property string metalTex
                required property string opacityTex
                required property bool baseAlpha
                required property bool opacityAlpha
                readonly property bool checker: root.displayMode === "checker"
                readonly property bool textured: checker || tex !== ""
                readonly property bool sharp: !checker

                source: meshUrl
                pickable: true
                materials: root.showNormals ? [frontFaces] : [fabric]
                PrincipledMaterial {
                    id: fabric
                    baseColor: pieceItem.checker ? "#ffffff" : (pieceItem.tex !== "" ? "#ffffff" : pieceItem.tint)
                    baseColorMap: pieceItem.textured ? fabricTexture : null
                    normalMap: pieceItem.sharp && pieceItem.normalTex !== "" ? normalTexture : null
                    roughnessMap: pieceItem.sharp && pieceItem.roughTex !== "" ? roughnessTexture : null
                    metalnessMap: pieceItem.sharp && pieceItem.metalTex !== "" ? metallicTexture : null
                    opacityMap: pieceItem.sharp && pieceItem.opacityTex !== "" ? opacityTexture : null
                    opacityChannel: pieceItem.opacityAlpha ? Material.A : Material.R
                    roughness: pieceItem.roughTex !== "" ? 1 : pieceItem.rough
                    metalness: pieceItem.metalTex !== "" ? 1 : pieceItem.metal
                    opacity: pieceItem.alpha
                    alphaMode: pieceItem.alpha < 0.999 || pieceItem.baseAlpha
                               || (pieceItem.sharp && pieceItem.opacityTex !== "")
                        ? PrincipledMaterial.Blend : PrincipledMaterial.Opaque
                    cullMode: Material.NoCulling
                    emissiveFactor: pieceItem.sel ? Qt.vector3d(0.16, 0.12, 0.02) : Qt.vector3d(0, 0, 0)
                }
                // Normal direction: this model draws only the front of each face, the one inside only the back.
                // A little glow keeps the shape readable where the light falls on the other side.
                PrincipledMaterial {
                    id: frontFaces
                    baseColor: "#3f78e0"
                    roughness: 0.8
                    cullMode: Material.BackFaceCulling
                    emissiveFactor: pieceItem.sel ? Qt.vector3d(0.16, 0.28, 0.55) : Qt.vector3d(0.08, 0.14, 0.3)
                }
                Model {
                    visible: root.showNormals
                    source: pieceItem.meshUrl
                    materials: PrincipledMaterial {
                        baseColor: "#e04848"
                        roughness: 0.8
                        cullMode: Material.FrontFaceCulling
                        emissiveFactor: pieceItem.sel ? Qt.vector3d(0.6, 0.16, 0.16) : Qt.vector3d(0.32, 0.08, 0.08)
                    }
                }
                Texture {
                    id: fabricTexture
                    source: pieceItem.checker ? App.checkerTexture : pieceItem.tex
                    scaleU: pieceItem.rep
                    scaleV: pieceItem.rep
                    tilingModeHorizontal: Texture.Repeat
                    tilingModeVertical: Texture.Repeat
                    generateMipmaps: true
                    mipFilter: Texture.Linear
                }
                Texture {
                    id: normalTexture
                    source: pieceItem.normalTex
                    scaleU: pieceItem.rep
                    scaleV: pieceItem.rep
                    tilingModeHorizontal: Texture.Repeat
                    tilingModeVertical: Texture.Repeat
                    generateMipmaps: true
                    mipFilter: Texture.Linear
                }
                Texture {
                    id: roughnessTexture
                    source: pieceItem.roughTex
                    scaleU: pieceItem.rep
                    scaleV: pieceItem.rep
                    tilingModeHorizontal: Texture.Repeat
                    tilingModeVertical: Texture.Repeat
                    generateMipmaps: true
                    mipFilter: Texture.Linear
                }
                Texture {
                    id: metallicTexture
                    source: pieceItem.metalTex
                    scaleU: pieceItem.rep
                    scaleV: pieceItem.rep
                    tilingModeHorizontal: Texture.Repeat
                    tilingModeVertical: Texture.Repeat
                    generateMipmaps: true
                    mipFilter: Texture.Linear
                }
                Texture {
                    id: opacityTexture
                    source: pieceItem.opacityTex
                    scaleU: pieceItem.rep
                    scaleV: pieceItem.rep
                    tilingModeHorizontal: Texture.Repeat
                    tilingModeVertical: Texture.Repeat
                    generateMipmaps: true
                    mipFilter: Texture.Linear
                }
            }
        }

        Repeater3D {
            model: colliderModel
            delegate: Node {
                id: colliderItem
                required property string cid
                required property string shape
                required property bool ghostVisible
                required property bool selected
                required property real px
                required property real py
                required property real pz
                required property real qw
                required property real qx
                required property real qy
                required property real qz
                required property real sx
                required property real sy
                required property real sz
                position: Qt.vector3d(px, py, pz)
                rotation: Qt.quaternion(qw, qx, qy, qz)
                visible: ghostVisible
                readonly property real capsuleLength: Math.max(0, sy - sx)
                PrincipledMaterial {
                    id: ghostMaterial
                    baseColor: selected ? "#ffd166" : "#4cc9f0"
                    opacity: selected ? 0.32 : 0.2
                    alphaMode: PrincipledMaterial.Blend
                    cullMode: Material.NoCulling
                    lighting: PrincipledMaterial.NoLighting
                    emissiveFactor: selected ? Qt.vector3d(0.35, 0.25, 0.05) : Qt.vector3d(0.02, 0.08, 0.1)
                }
                Model {
                    property string colliderId: colliderItem.cid
                    visible: shape === "Sphere"
                    pickable: root.colliderPicking && ghostVisible
                    source: "#Sphere"
                    scale: Qt.vector3d(sx / 100, sx / 100, sx / 100)
                    materials: ghostMaterial
                }
                Model {
                    property string colliderId: colliderItem.cid
                    visible: shape === "Box"
                    pickable: root.colliderPicking && ghostVisible
                    source: "#Cube"
                    scale: Qt.vector3d(sx / 100, sy / 100, sz / 100)
                    materials: ghostMaterial
                }
                Node {
                    visible: shape === "Capsule"
                    Model {
                        property string colliderId: colliderItem.cid
                        pickable: root.colliderPicking && ghostVisible
                        source: "#Cylinder"
                        scale: Qt.vector3d(sx / 100, capsuleLength / 100, sx / 100)
                        materials: ghostMaterial
                    }
                    Model {
                        property string colliderId: colliderItem.cid
                        pickable: root.colliderPicking && ghostVisible
                        source: "#Sphere"
                        y: capsuleLength / 2
                        scale: Qt.vector3d(sx / 100, sx / 100, sx / 100)
                        materials: ghostMaterial
                    }
                    Model {
                        property string colliderId: colliderItem.cid
                        pickable: root.colliderPicking && ghostVisible
                        source: "#Sphere"
                        y: -capsuleLength / 2
                        scale: Qt.vector3d(sx / 100, sx / 100, sx / 100)
                        materials: ghostMaterial
                    }
                }
            }
        }

        // Topology overlay: the outline of every face.
        Model {
            visible: root.wireframe && root.wireSource !== ""
            source: root.wireSource
            materials: PrincipledMaterial { baseColor: "#14161a"; lighting: PrincipledMaterial.NoLighting }
        }

        // Threads between stitched edges that have not been pulled together yet.
        Model {
            visible: root.showThreads && root.threadSource !== ""
            source: root.threadSource
            materials: PrincipledMaterial { baseColor: "#ff5a5f"; lighting: PrincipledMaterial.NoLighting }
        }

        // Pinned vertices stay where they are; the brush selection is a brighter, temporary highlight.
        Model {
            visible: root.pinSource !== ""
            source: root.pinSource
            materials: PrincipledMaterial {
                baseColor: "#ff8a1f"
                lighting: PrincipledMaterial.NoLighting
                cullMode: Material.NoCulling
            }
        }
        Model {
            visible: root.pinSelectionSource !== ""
            source: root.pinSelectionSource
            materials: PrincipledMaterial {
                baseColor: "#ffe14d"
                lighting: PrincipledMaterial.NoLighting
                cullMode: Material.NoCulling
            }
        }
    }

    // Move/rotate handles for the selected pieces, drawn in their own layer so the garment never hides them.
    View3D {
        id: gizmoView
        anchors.fill: parent
        camera: root.orthographic ? gizmoOrtho : gizmoCamera
        visible: root.hasGizmo && root.showGizmo && !App.simulating && !root.pinchMode && !root.ripMode && !root.measuring && !App.pinBrush
        environment: SceneEnvironment { backgroundMode: SceneEnvironment.Transparent; antialiasingMode: SceneEnvironment.MSAA }

        Node {
            position: root.target
            eulerRotation: Qt.vector3d(root.pitch, root.yaw, 0)
            PerspectiveCamera { id: gizmoCamera; z: root.distance; clipNear: 0.02; clipFar: 80; fieldOfView: root.fieldOfView }
            OrthographicCamera { id: gizmoOrtho; z: 20; clipNear: 0.02; clipFar: 80; horizontalMagnification: root.magnification; verticalMagnification: root.magnification }
        }

        component Handle: Model {
            property string part: ""
            property color tint: "white"
            pickable: true
            materials: PrincipledMaterial {
                baseColor: mouse.activePart === part ? "#ffe066" : tint
                lighting: PrincipledMaterial.NoLighting
            }
        }

        Node {
            position: root.gizmoOrigin
            // Keeps the handles the same size on screen whatever the zoom.
            scale: Qt.vector3d(root.distance * 0.085, root.distance * 0.085, root.distance * 0.085)
            // Q shows every handle; W, E and R only those that move, rotate or scale.
            readonly property bool moves: App.gizmoMode === "Full" || App.gizmoMode === "Move"
            readonly property bool turns: App.gizmoMode === "Full" || App.gizmoMode === "Rotate"
            readonly property bool scales: App.gizmoMode === "Full" || App.gizmoMode === "Scale"
            Handle { part: "tx"; tint: "#e5484d"; source: App.gizmoArrow; eulerRotation.z: -90; visible: parent.moves }
            Handle { part: "ty"; tint: "#46a758"; source: App.gizmoArrow; visible: parent.moves }
            Handle { part: "tz"; tint: "#3e7bdc"; source: App.gizmoArrow; eulerRotation.x: 90; visible: parent.moves }
            Handle { part: "rx"; tint: "#e5484d"; source: App.gizmoRing; eulerRotation.z: -90; visible: parent.turns }
            Handle { part: "ry"; tint: "#46a758"; source: App.gizmoRing; visible: parent.turns }
            Handle { part: "rz"; tint: "#3e7bdc"; source: App.gizmoRing; eulerRotation.x: 90; visible: parent.turns }
            // Scale boxes: beyond the arrow tips when everything is shown, on short stalks on their own. The
            // white box in the middle scales evenly. "#Cube" is 100 units wide.
            Handle { part: "sx"; tint: "#e5484d"; source: "#Cube"; x: root.scaleReach; scale: Qt.vector3d(0.0011, 0.0011, 0.0011); visible: parent.scales }
            Handle { part: "sy"; tint: "#46a758"; source: "#Cube"; y: root.scaleReach; scale: Qt.vector3d(0.0011, 0.0011, 0.0011); visible: parent.scales }
            Handle { part: "sz"; tint: "#3e7bdc"; source: "#Cube"; z: root.scaleReach; scale: Qt.vector3d(0.0011, 0.0011, 0.0011); visible: parent.scales }
            Handle { part: "su"; tint: "#f2f3f5"; source: "#Cube"; scale: Qt.vector3d(0.0013, 0.0013, 0.0013); visible: parent.scales }
            Handle { part: "sx"; tint: "#e5484d"; source: "#Cube"; x: root.scaleReach / 2; scale: Qt.vector3d(root.scaleReach / 100, 0.00025, 0.00025); visible: App.gizmoMode === "Scale" }
            Handle { part: "sy"; tint: "#46a758"; source: "#Cube"; y: root.scaleReach / 2; scale: Qt.vector3d(0.00025, root.scaleReach / 100, 0.00025); visible: App.gizmoMode === "Scale" }
            Handle { part: "sz"; tint: "#3e7bdc"; source: "#Cube"; z: root.scaleReach / 2; scale: Qt.vector3d(0.00025, 0.00025, root.scaleReach / 100); visible: App.gizmoMode === "Scale" }
        }
    }

    // The ruler, drawn over the scene so the garment never hides it.
    Canvas {
        id: rulerCanvas
        anchors.fill: parent
        visible: root.rulerPlaced && root.measuring
        renderStrategy: Canvas.Cooperative
        readonly property var cameraState: [root.yaw, root.pitch, root.distance, root.target, root.orthographic, width, height]
        onCameraStateChanged: Qt.callLater(requestPaint)
        onVisibleChanged: if (visible) requestPaint()
        onPaint: {
            const ctx = getContext("2d")
            ctx.reset()
            if (!root.rulerPlaced)
                return
            const a = view.mapFrom3DScene(root.rulerA), b = view.mapFrom3DScene(root.rulerB)
            ctx.strokeStyle = App.themeAnnotation; ctx.lineWidth = 2
            ctx.setLineDash(root.rulerOpen ? [6, 4] : [])
            ctx.beginPath(); ctx.moveTo(a.x, a.y); ctx.lineTo(b.x, b.y); ctx.stroke()
            ctx.setLineDash([])
            ctx.fillStyle = App.themeAnnotation; ctx.strokeStyle = "#1b1c1f"; ctx.lineWidth = 1
            for (const p of [a, b]) {
                ctx.beginPath(); ctx.arc(p.x, p.y, 4.5, 0, Math.PI * 2); ctx.fill(); ctx.stroke()
            }
            const text = root.rulerText()
            ctx.font = "bold 11px sans-serif"
            ctx.textAlign = "center"
            const w = ctx.measureText(text).width + 12, mx = (a.x + b.x) / 2, my = (a.y + b.y) / 2 - 16
            ctx.fillStyle = Qt.rgba(0.07, 0.07, 0.09, 0.88)
            ctx.strokeStyle = App.themeAnnotation
            ctx.beginPath(); ctx.roundedRect(Math.round(mx - w / 2) + 0.5, Math.round(my - 9) + 0.5, w, 18, 4, 4); ctx.fill(); ctx.stroke()
            ctx.fillStyle = App.themeAnnotationFill
            ctx.fillText(text, mx, my + 4)
        }
    }

    // The stroke being drawn with Rip, over the cloth so it stays visible.
    Canvas {
        id: ripCanvas
        anchors.fill: parent
        visible: mouse.mode === 7 && mouse.ripPoints.length > 1
        renderStrategy: Canvas.Cooperative
        readonly property var cameraState: [root.yaw, root.pitch, root.distance, root.target, root.orthographic, width, height]
        onCameraStateChanged: Qt.callLater(requestPaint)
        onVisibleChanged: if (visible) requestPaint()
        onPaint: {
            const ctx = getContext("2d")
            ctx.reset()
            if (mouse.ripPoints.length < 2)
                return
            ctx.strokeStyle = "#e5484d"
            ctx.lineWidth = 2.5
            ctx.lineJoin = "round"
            const stroke = mouse.ripStraight && mouse.ripPoints.length > 1
                ? [mouse.ripPoints[0], mouse.ripPoints[mouse.ripPoints.length - 1]]
                : mouse.ripPoints
            ctx.beginPath()
            for (let i = 0; i < stroke.length; i++) {
                const p = view.mapFrom3DScene(stroke[i])
                if (i === 0) ctx.moveTo(p.x, p.y)
                else ctx.lineTo(p.x, p.y)
            }
            ctx.stroke()
            ctx.fillStyle = "#ffe066"
            for (const end of [mouse.ripPoints[0], mouse.ripPoints[mouse.ripPoints.length - 1]]) {
                const p = view.mapFrom3DScene(end)
                ctx.beginPath(); ctx.arc(p.x, p.y, 3.5, 0, Math.PI * 2); ctx.fill()
            }
        }
    }

    Canvas {
        id: pinchCanvas
        anchors.fill: parent
        visible: root.pinchMode && mouse.pinchRingVisible
        renderStrategy: Canvas.Cooperative
        readonly property var ringState: [root.pinchRadiusCm, root.yaw, root.pitch, root.distance, root.target,
                                          root.orthographic, width, height, mouse.pinchRingCentre, App.imperial,
                                          App.pinchSymmetry, App.pinchSymmetryX, App.pinchSymmetryY,
                                          App.pinchSymmetryZ, mouse.pinchMirrorPlaneY]
        onRingStateChanged: Qt.callLater(requestPaint)
        onVisibleChanged: if (visible) requestPaint()
        onPaint: {
            const ctx = getContext("2d")
            ctx.reset()
            if (!root.pinchMode || !mouse.pinchRingVisible)
                return
            const centre = mouse.pinchRingCentre
            const p = view.mapFrom3DScene(centre)
            const cam = root.activeCamera
            const depth = Math.max(1e-4, centre.minus(cam.scenePosition).dotProduct(cam.forward))
            const metresPerPixel = root.orthographic
                ? 1 / root.magnification
                : 2 * depth * Math.tan(root.fieldOfView * Math.PI / 360) / Math.max(1, view.height)
            const radius = Math.max(2, (root.pinchRadiusCm / 100) / metresPerPixel)
            for (const mirror of root.pinchMirrorPoints(centre, mouse.pinchMirrorPlaneY)) {
                const mp = view.mapFrom3DScene(mirror)
                const mirrorDepth = Math.max(1e-4, mirror.minus(cam.scenePosition).dotProduct(cam.forward))
                const mirrorPixels = root.orthographic
                    ? metresPerPixel
                    : 2 * mirrorDepth * Math.tan(root.fieldOfView * Math.PI / 360) / Math.max(1, view.height)
                const mirrorRadius = Math.max(2, (root.pinchRadiusCm / 100) / mirrorPixels)
                ctx.fillStyle = root.pinchMirrorFill
                ctx.beginPath(); ctx.arc(mp.x, mp.y, mirrorRadius, 0, Math.PI * 2); ctx.fill()
                ctx.strokeStyle = root.pinchMirrorStroke
                ctx.lineWidth = 1.2
                ctx.setLineDash([4, 4])
                ctx.beginPath(); ctx.arc(mp.x, mp.y, mirrorRadius, 0, Math.PI * 2); ctx.stroke()
                ctx.setLineDash([])
            }
            ctx.fillStyle = Qt.rgba(1, 1, 1, 0.06)
            ctx.beginPath(); ctx.arc(p.x, p.y, radius, 0, Math.PI * 2); ctx.fill()
            ctx.strokeStyle = App.themeAnnotation
            ctx.lineWidth = 1.5
            ctx.setLineDash([5, 4])
            ctx.beginPath(); ctx.arc(p.x, p.y, radius, 0, Math.PI * 2); ctx.stroke()
            ctx.setLineDash([])
            const text = App.imperial ? (root.pinchRadiusCm / 2.54).toFixed(2) + " in" : root.pinchRadiusCm.toFixed(1) + " cm"
            ctx.font = "bold 11px sans-serif"
            ctx.textAlign = "center"
            const w = ctx.measureText(text).width + 12
            const labelY = p.y - radius - 8
            ctx.fillStyle = Qt.rgba(0.07, 0.07, 0.09, 0.88)
            ctx.strokeStyle = App.themeAnnotation
            ctx.beginPath(); ctx.roundedRect(Math.round(p.x - w / 2) + 0.5, Math.round(labelY - 9) + 0.5, w, 18, 4, 4); ctx.fill(); ctx.stroke()
            ctx.fillStyle = App.themeAnnotationFill
            ctx.fillText(text, p.x, labelY + 4)
        }
    }

    // The box dragged with the pin brush, over the scene.
    Rectangle {
        id: pinBox
        visible: mouse.pinDragging && mouse.mode === 6
        x: Math.min(mouse.pressX, mouse.lastX)
        y: Math.min(mouse.pressY, mouse.lastY)
        width: Math.abs(mouse.lastX - mouse.pressX)
        height: Math.abs(mouse.lastY - mouse.pressY)
        color: Qt.rgba(1, 0.88, 0.3, 0.10)
        border.color: "#ffe14d"
        border.width: 1
    }

    MouseArea {
        id: mouse
        anchors.fill: parent
        acceptedButtons: Qt.LeftButton | Qt.MiddleButton | Qt.RightButton
        property real lastX: 0
        property real lastY: 0
        property real travelled: 0
        property int mode: 0   // 1 orbit, 2 pan, 3 dragging a handle, 4 pinching cloth, 5 placing a ruler end, 6 pin box, 7 ripping, 8 dolly zoom
        hoverEnabled: root.rulerOpen || root.pinchMode
        property vector3d pinchStart: Qt.vector3d(0, 0, 0)
        property real pinchScale: 0
        property vector3d pinchRingCentre: Qt.vector3d(0, 0, 0)
        property bool pinchRingVisible: false
        property real pinchMirrorPlaneY: 0
        property string ripPieceId: ""
        property var ripPoints: []
        property bool ripPulling: false
        property bool ripStraight: false
        property real ripLastX: 0
        property real ripLastY: 0
        property bool pinDragging: false
        property bool pinAdditive: false
        cursorShape: mode === 4 ? Qt.ClosedHandCursor
            : mode === 8 ? Qt.SizeVerCursor
            : mode === 7 ? Qt.CrossCursor
            : App.pinBrush ? Qt.CrossCursor
            : root.ripMode ? Qt.CrossCursor
            : root.pinchMode ? Qt.OpenHandCursor : Qt.ArrowCursor
        property string activePart: ""
        property real pressX: 0
        property real pressY: 0
        property real startAngle: 0
        property real turned: 0
        property real lastAngle: 0

        function axisOf(part) {
            const a = part.charAt(1)
            return a === "x" ? Qt.vector3d(1, 0, 0) : a === "y" ? Qt.vector3d(0, 1, 0) : Qt.vector3d(0, 0, 1)
        }

        function dragHandle(x, y, snap) {
            if (activePart === "su") {
                // The middle box scales evenly: drag up or to the right to grow, down or to the left to shrink.
                App.gizmoScale("u", Math.max(0.05, 1 + ((x - pressX) - (y - pressY)) / 150), snap)
                return
            }
            const axis = axisOf(activePart)
            const origin = gizmoView.mapFrom3DScene(dragOrigin)
            if (activePart.charAt(0) === "s") {
                // A box on an axis scales by how far it is pulled along that axis from where it was.
                const tip = gizmoView.mapFrom3DScene(dragOrigin.plus(axis))
                const sx = tip.x - origin.x, sy = tip.y - origin.y
                const length2 = sx * sx + sy * sy
                if (length2 < 1e-6)
                    return
                const amount = ((x - pressX) * sx + (y - pressY) * sy) / length2
                App.gizmoScale(activePart.charAt(1), Math.max(0.05, 1 + amount / (root.distance * 0.085 * root.scaleReach)), snap)
            } else if (activePart.charAt(0) === "t") {
                // Slide along the axis by as much as the cursor moved along the axis as it appears on screen.
                const tip = gizmoView.mapFrom3DScene(dragOrigin.plus(axis))
                const sx = tip.x - origin.x, sy = tip.y - origin.y
                const length2 = sx * sx + sy * sy
                if (length2 < 1e-6)
                    return
                const amount = ((x - pressX) * sx + (y - pressY) * sy) / length2
                App.gizmoMove(axis.x * amount, axis.y * amount, axis.z * amount, snap)
            } else {
                // Turn by the angle the cursor sweeps around the handle centre, counting past half turns.
                const angle = Math.atan2(y - origin.y, x - origin.x)
                let step = angle - lastAngle
                if (step > Math.PI) step -= 2 * Math.PI
                if (step < -Math.PI) step += 2 * Math.PI
                turned += step
                lastAngle = angle
                const facing = axis.dotProduct(gizmoCamera.forward) > 0 ? 1 : -1
                App.gizmoRotate(activePart.charAt(1), turned * facing * 180 / Math.PI)
            }
        }
        property vector3d dragOrigin: Qt.vector3d(0, 0, 0)

        onPressed: (e) => {
            root.forceActiveFocus()
            lastX = e.x; lastY = e.y; travelled = 0
            pressX = e.x; pressY = e.y
            if (e.button === Qt.LeftButton && gizmoView.visible) {
                const hit = gizmoView.pick(e.x, e.y)
                if (hit.objectHit && hit.objectHit.part
                        && (hit.objectHit.part.charAt(0) === "s" ? App.gizmoBeginScale() : App.gizmoBegin())) {
                    activePart = hit.objectHit.part
                    dragOrigin = root.gizmoOrigin
                    const origin = gizmoView.mapFrom3DScene(dragOrigin)
                    lastAngle = Math.atan2(e.y - origin.y, e.x - origin.x)
                    turned = 0
                    mode = 3
                    return
                }
            }
            if (root.mouseMatches("view.orbit", e)) {
                // The orbit gesture set in Preferences (Ctrl-drag by default); it wins over the tools, so the
                // camera can be turned anywhere, also while Pinch or the Ruler is active.
                mode = 1
                return
            }
            if (root.mouseMatches("view.dolly3d", e)) {
                // Vertical drag moves the camera; it comes before pan so a configured Dolly gesture wins over
                // middle-button pan.
                mode = 8
                return
            }
            if (e.button !== Qt.LeftButton && root.mouseMatches("view.pan3d", e)) {
                mode = 2
                return
            }
            if (e.button === Qt.LeftButton && App.pinBrush && !(e.modifiers & Qt.ControlModifier)) {
                // Pin brush: drag a box from anywhere, or click a vertex. Shift keeps the earlier selection.
                pinAdditive = (e.modifiers & Qt.ShiftModifier) !== 0
                pinDragging = true
                mode = 6
                return
            }
            if (e.button === Qt.LeftButton && root.ripMode) {
                // Rip: the stroke may start outside the cloth and may stop outside it; only the part on the piece
                // is recorded, and the tear is carried to the outline. Shift makes the tear a straight line.
                ripStraight = (e.modifiers & Qt.ShiftModifier) !== 0
                ripPieceId = ""
                ripPoints = []
                ripLastX = e.x
                ripLastY = e.y
                ripPulling = false
                const hit = view.pick(e.x, e.y)
                if (hit.objectHit && hit.objectHit.pid) {
                    ripPieceId = hit.objectHit.pid
                    ripPoints = [hit.scenePosition]
                    pinchStart = hit.scenePosition
                    const depth = hit.scenePosition.minus(camera.scenePosition).dotProduct(camera.forward)
                    pinchScale = root.orthographic ? 1 / root.magnification : 2 * depth * Math.tan(camera.fieldOfView * Math.PI / 360) / view.height
                    ripPulling = App.ripPullBegin(hit.scenePosition.x, hit.scenePosition.y, hit.scenePosition.z)
                }
                mode = 7
                ripCanvas.requestPaint()
                return
            }
            if (e.button === Qt.LeftButton && root.pinchMode && !(e.modifiers & Qt.ShiftModifier)) {
                // Pinch: take hold of the cloth under the cursor. The orbit gesture still turns the camera.
                const hit = view.pick(e.x, e.y)
                if (hit.objectHit && hit.objectHit.pid
                        && App.pinchBegin(hit.objectHit.pid, hit.scenePosition.x, hit.scenePosition.y, hit.scenePosition.z)) {
                    pinchStart = hit.scenePosition
                    pinchRingCentre = hit.scenePosition
                    pinchRingVisible = true
                    pinchMirrorPlaneY = root.pinchMirrorPlane(hit.objectHit.pid)
                    pinchCanvas.requestPaint()
                    // Metres per pixel at the depth of the grabbed point, so the cloth stays under the cursor.
                    const depth = hit.scenePosition.minus(camera.scenePosition).dotProduct(camera.forward)
                    pinchScale = root.orthographic ? 1 / root.magnification : 2 * depth * Math.tan(camera.fieldOfView * Math.PI / 360) / view.height
                    mode = 4
                    return
                }
            }
            if (e.button === Qt.LeftButton && root.measuring && !(e.modifiers & Qt.ShiftModifier)) {
                // Ruler: press on a surface to place an end. The orbit gesture still turns the camera.
                const hit = view.pick(e.x, e.y)
                if (hit.objectHit) {
                    if (root.rulerOpen) {
                        root.rulerB = hit.scenePosition
                        root.rulerOpen = false
                    } else {
                        root.rulerA = root.rulerB = hit.scenePosition
                        root.rulerPlaced = true
                        root.rulerOpen = true
                    }
                    mode = 5
                    rulerCanvas.requestPaint()
                    return
                }
            }
            if (root.mouseMatches("view.pan3d", e)) {
                // Left-button pan gestures come after the tools that keep the left button for themselves.
                mode = 2
                return
            }
            // Plain left-drag belongs to the current tool; the camera gestures are set in Preferences.
            mode = 0
        }
        onPositionChanged: (e) => {
            const dx = e.x - lastX, dy = e.y - lastY
            lastX = e.x; lastY = e.y
            travelled += Math.abs(dx) + Math.abs(dy)
            if (mode === 3) {
                dragHandle(e.x, e.y, (e.modifiers & Qt.ShiftModifier) !== 0)
            } else if (mode === 5 || (mode === 0 && root.rulerOpen)) {
                // The far end of the ruler follows the pointer across any surface.
                const hit = view.pick(e.x, e.y)
                if (hit.objectHit) {
                    root.rulerB = hit.scenePosition
                    rulerCanvas.requestPaint()
                }
            } else if (mode === 4) {
                const mx = (e.x - pressX) * pinchScale, my = (pressY - e.y) * pinchScale
                const r = root.activeCamera.right, u = root.activeCamera.up
                const target = Qt.vector3d(pinchStart.x + r.x * mx + u.x * my,
                                           pinchStart.y + r.y * mx + u.y * my,
                                           pinchStart.z + r.z * mx + u.z * my)
                App.pinchMove(target.x, target.y, target.z)
                pinchRingCentre = target
                pinchRingVisible = true
                pinchCanvas.requestPaint()
            } else if (mode === 7) {
                // Sample across the whole pointer movement, so a fast stroke over the cloth is not missed and a
                // stroke that starts or ends in empty space still picks up the cloth it crosses.
                const dx = e.x - ripLastX, dy = e.y - ripLastY
                const count = Math.max(1, Math.ceil(Math.hypot(dx, dy) / 6))
                for (let i = 1; i <= count; i++) {
                    const hit = view.pick(ripLastX + dx * i / count, ripLastY + dy * i / count)
                    if (hit.objectHit && hit.objectHit.pid) {
                        if (ripPieceId === "")
                            ripPieceId = hit.objectHit.pid
                        if (hit.objectHit.pid === ripPieceId) {
                            const last = ripPoints.length > 0 ? ripPoints[ripPoints.length - 1] : null
                            if (last === null || hit.scenePosition.minus(last).length() > 0.002)
                                ripPoints = ripPoints.concat([hit.scenePosition])
                        }
                    }
                }
                ripLastX = e.x
                ripLastY = e.y
                ripCanvas.requestPaint()
                if (ripPulling) {
                    const mx = (e.x - pressX) * pinchScale, my = (pressY - e.y) * pinchScale
                    const r = root.activeCamera.right, u = root.activeCamera.up
                    App.ripPullMove(pinchStart.x + r.x * mx + u.x * my, pinchStart.y + r.y * mx + u.y * my, pinchStart.z + r.z * mx + u.z * my)
                }
            } else if (mode === 8) {
                // Drag up to dolly in, down to dolly out; Mouse Sensitivity scales the movement.
                root.zoomBy(-dy * App.mouseSensitivity)
            } else if (mode === 1) {
                const speed = 0.4 * App.mouseSensitivity
                root.yaw -= dx * speed
                root.pitch = Math.max(-89, Math.min(89, root.pitch - dy * speed))
            } else if (mode === 2) {
                // Slide the orbit centre in the camera plane; scale by distance so the scene follows the cursor.
                const k = root.distance * 0.0016 * App.mouseSensitivity
                const r = root.activeCamera.right, u = root.activeCamera.up
                root.target = Qt.vector3d(root.target.x - (r.x * dx - u.x * dy) * k,
                                          root.target.y - (r.y * dx - u.y * dy) * k,
                                          root.target.z - (r.z * dx - u.z * dy) * k)
            } else if (mode === 0 && root.pinchMode) {
                const hit = view.pick(e.x, e.y)
                const onCloth = hit.objectHit && hit.objectHit.pid
                pinchRingVisible = !!onCloth
                if (onCloth) {
                    pinchRingCentre = hit.scenePosition
                    pinchMirrorPlaneY = root.pinchMirrorPlane(hit.objectHit.pid)
                }
                pinchCanvas.requestPaint()
            }
        }
        onReleased: (e) => {
            if (mode === 3) {
                App.gizmoEnd()
                activePart = ""
            } else if (mode === 8) {
                // A Dolly drag changes the camera only; it never selects or opens a menu.
            } else if (mode === 6) {
                pinDragging = false
                const add = pinAdditive
                // Net movement, not the path length, so a shaky click still counts as a click.
                if (Math.abs(e.x - pressX) + Math.abs(e.y - pressY) < 4) {
                    const hit = view.pick(e.x, e.y)
                    if (hit.objectHit && hit.objectHit.pid)
                        App.pinClick(hit.objectHit.pid, hit.scenePosition.x, hit.scenePosition.y, hit.scenePosition.z, add)
                    else if (!add)
                        App.clearPinSelection()
                } else {
                    root.pinBoxSelectAll(pressX, pressY, e.x, e.y, add)
                }
            } else if (mode === 4) {
                App.pinchEnd()
                const hit = view.pick(e.x, e.y)
                const onCloth = hit.objectHit && hit.objectHit.pid
                pinchRingVisible = root.pinchMode && !!onCloth
                if (onCloth) {
                    pinchRingCentre = hit.scenePosition
                    pinchMirrorPlaneY = root.pinchMirrorPlane(hit.objectHit.pid)
                }
                pinchCanvas.requestPaint()
            } else if (mode === 7) {
                if (ripPulling)
                    App.ripPullEnd()
                ripPulling = false
                const ends = ripStraight && ripPoints.length >= 2
                    ? [ripPoints[0], ripPoints[ripPoints.length - 1]]
                    : ripPoints
                if (ends.length >= 2)
                    App.rip(ripPieceId, JSON.stringify(ends.map(p => [p.x, p.y, p.z])))
                ripPoints = []
                ripPieceId = ""
                ripStraight = false
                ripCanvas.requestPaint()
            } else if (mode === 5) {
                // A drag places both ends at once; a click leaves the far end following the pointer.
                if (travelled >= 4)
                    root.rulerOpen = false
            } else if (travelled < 4 && e.button === Qt.RightButton) {
                const hit = view.pick(e.x, e.y)
                if (hit.objectHit && hit.objectHit.colliderId) {
                    App.selectCollider(hit.objectHit.colliderId)
                } else if (App.pinBrush) {
                    App.activate3D(hit.objectHit && hit.objectHit.pid ? hit.objectHit.pid : "")
                    root.pinMenuRequested()
                } else {
                    App.contextSelectIn3D(hit.objectHit && hit.objectHit.pid ? hit.objectHit.pid : "")
                    root.contextMenuRequested()
                }
            } else if (travelled < 4 && e.button === Qt.LeftButton && App.pinBrush) {
                // Shift/Ctrl-click, or a click that missed the cloth: add a vertex or clear the brush selection.
                const hit = view.pick(e.x, e.y)
                const add = (e.modifiers & Qt.ControlModifier) !== 0 || (e.modifiers & Qt.ShiftModifier) !== 0
                if (hit.objectHit && hit.objectHit.pid)
                    App.pinClick(hit.objectHit.pid, hit.scenePosition.x, hit.scenePosition.y, hit.scenePosition.z, add)
                else if (!add)
                    App.clearPinSelection()
            } else if (travelled < 4 && e.button === Qt.LeftButton && root.measuring) {
                root.clearRuler()      // a click on empty space
            } else if (travelled < 4 && e.button === Qt.LeftButton && !root.ripMode) {
                // A click without dragging selects the collider or piece under the cursor.
                const hit = view.pick(e.x, e.y)
                if (hit.objectHit && hit.objectHit.colliderId) {
                    App.selectCollider(hit.objectHit.colliderId)
                } else {
                    const additive = (e.modifiers & Qt.ControlModifier) !== 0 || (e.modifiers & Qt.ShiftModifier) !== 0
                    App.selectIn3D(hit.objectHit && hit.objectHit.pid ? hit.objectHit.pid : "", additive)
                }
            }
            mode = 0
        }
        onCanceled: {
            if (mode === 3) App.gizmoEnd()
            if (mode === 4) {
                App.pinchEnd()
                pinchRingVisible = false
                pinchCanvas.requestPaint()
            }
            if (mode === 7) {
                if (ripPulling)
                    App.ripPullEnd()
                ripPulling = false
                ripPoints = []
                ripPieceId = ""
                ripStraight = false
                ripCanvas.requestPaint()
            }
            if (mode === 6)
                pinDragging = false
            pinAdditive = false
            activePart = ""
            mode = 0
        }
        onExited: {
            if (mode === 0) {
                pinchRingVisible = false
                pinchCanvas.requestPaint()
            }
        }
        onWheel: (e) => {
            if (root.wheelMatches("view.dolly3d", e)) {
                e.accepted = true
                root.zoomBy(e.angleDelta.y)
                return
            }
            if (!root.wheelMatches("view.zoom3d", e))
                return
            e.accepted = true
            root.zoomBy(e.angleDelta.y)
        }
    }

    Label {
        id: viewTitle
        anchors { left: parent.left; top: parent.top; margins: 8; right: viewButtons.left; rightMargin: 12 }
        elide: Text.ElideRight
        text: tr("3D Garment")
        font.bold: true
        opacity: 0.75
    }
    // Key for the normal direction colours.
    RowLayout {
        visible: root.showNormals
        anchors { left: parent.left; top: viewTitle.bottom; leftMargin: 8; topMargin: 6 }
        spacing: 6
        Rectangle { implicitWidth: 12; implicitHeight: 12; radius: 2; color: "#3f78e0" }
        Label { text: tr("Front (normal side)"); font.pixelSize: 11; opacity: 0.85 }
        Rectangle { implicitWidth: 12; implicitHeight: 12; radius: 2; color: "#e04848"; Layout.leftMargin: 8 }
        Label { text: tr("Back"); font.pixelSize: 11; opacity: 0.85 }
    }

    RowLayout {
        id: viewButtons
        anchors { right: parent.right; top: parent.top; margins: 6 }
        spacing: 4
        component ViewButton: ToolButton {
            font.pixelSize: 11
            implicitHeight: 24
            padding: 5
        }
        ViewButton { text: tr("view|Front"); onClicked: root.setView(0, -5) }
        ViewButton { text: tr("view|Side"); onClicked: root.setView(90, -5) }
        ViewButton { text: tr("view|Back"); onClicked: root.setView(180, -5) }
        ViewButton {
            text: tr("Ortho")
            checkable: true
            checked: root.orthographic
            onToggled: root.orthographic = checked
            ToolTip.visible: hovered
            readonly property string key: { App.keysRevision; return App.keyText("view.ortho") }
            ToolTip.text: tr("Orthographic view: no perspective, so parts of the garment can be compared in size") + (key !== "" ? " (" + key + ")" : "")
        }
        ToolSeparator { implicitHeight: 22 }
        ViewButton {
            text: tr("Checker")
            checkable: true
            checked: root.displayMode === "checker"
            onToggled: root.displayMode = checked ? "checker" : "shaded"
            ToolTip.visible: hovered
            ToolTip.text: tr("Show a checker texture to judge UVs and texel density")
        }
        ViewButton {
            text: tr("Wire")
            checkable: true
            checked: root.wireframe
            onToggled: root.wireframe = checked
            ToolTip.visible: hovered
            ToolTip.text: tr("Show the mesh topology")
        }
        ViewButton {
            text: tr("Pinch")
            checkable: true
            checked: root.pinchMode
            onToggled: {
                root.pinchMode = checked
                if (checked)
                    App.pinBrush = false
            }
            ToolTip.visible: hovered
            ToolTip.text: tr("Drag the cloth itself to tug it into place, during or after simulation")
        }
        ViewButton {
            text: tr("Rip")
            checkable: true
            checked: root.ripMode
            onToggled: {
                root.ripMode = checked
                if (checked) {
                    root.pinchMode = false
                    App.pinBrush = false
                }
            }
            ToolTip.visible: hovered
            readonly property string key: { App.keysRevision; return App.keyText("view.rip") }
            ToolTip.text: tr("Drag across the cloth to tear it; hold Shift for a straight tear. The stroke may start or end outside the garment") + (key !== "" ? " (" + key + ")" : "")
        }
        ViewButton {
            text: tr("Pin")
            checkable: true
            checked: App.pinBrush
            onToggled: {
                App.pinBrush = checked
                if (checked)
                    root.pinchMode = false
            }
            ToolTip.visible: hovered
            readonly property string key: { App.keysRevision; return App.keyText("view.pinBrush") }
            ToolTip.text: tr("Click cloth vertices, or drag a box, to pin them in place during simulation") + (key !== "" ? " (" + key + ")" : "")
        }
        ViewButton {
            text: tr("Gizmo")
            checkable: true
            checked: root.showGizmo
            onToggled: root.showGizmo = checked
            ToolTip.visible: hovered
            ToolTip.text: tr("Show handles to move (arrows) and rotate (rings) the selected pieces")
        }
        ViewButton {
            text: tr("Avatar")
            checkable: true
            checked: root.showAvatar
            onToggled: root.showAvatar = checked
        }
    }

    // Symmetry options, shown while Pinch is active. Every combination of the checked axes gets a mirrored hand.
    Rectangle {
        id: pinchSymmetryPanel
        visible: root.pinchMode
        anchors { top: viewButtons.bottom; right: viewButtons.right; topMargin: 5 }
        implicitWidth: pinchSymmetryRow.implicitWidth + 16
        implicitHeight: pinchSymmetryRow.implicitHeight + 6
        radius: 4
        color: palette.window
        border.color: palette.mid
        border.width: 1

        RowLayout {
            id: pinchSymmetryRow
            anchors.centerIn: parent
            spacing: 2
            CheckBox {
                text: tr("Symmetry")
                font.pixelSize: 11
                spacing: 5
                implicitHeight: 24
                checked: App.pinchSymmetry
                onToggled: App.pinchSymmetry = checked
                ToolTip.visible: hovered
                ToolTip.text: tr("Mirror Pinch on the checked axes: X left/right, Y up/down about the garment's middle, Z front/back")
            }
            CheckBox {
                text: "X"
                font.pixelSize: 11
                spacing: 5
                implicitHeight: 24
                enabled: App.pinchSymmetry
                checked: App.pinchSymmetryX
                onToggled: App.pinchSymmetryX = checked
            }
            CheckBox {
                text: "Y"
                font.pixelSize: 11
                spacing: 5
                implicitHeight: 24
                enabled: App.pinchSymmetry
                checked: App.pinchSymmetryY
                onToggled: App.pinchSymmetryY = checked
            }
            CheckBox {
                text: "Z"
                font.pixelSize: 11
                spacing: 5
                implicitHeight: 24
                enabled: App.pinchSymmetry
                checked: App.pinchSymmetryZ
                onToggled: App.pinchSymmetryZ = checked
            }
        }
    }

    Label {
        anchors { left: parent.left; right: rendererLabel.left; bottom: parent.bottom; margins: 8 }
        elide: Text.ElideRight
        opacity: 0.55
        font.pixelSize: 11
        text: App.pinBrush
            ? tr("Pin: click vertices or drag a box  ·  Shift: add to the selection  ·  Right-click: Pin menu  ·  %1: orbit").arg(orbitWords())
            : root.measuring ? tr("Ruler: click two points on the cloth or avatar, or drag between them  ·  Click empty space: clear  ·  %1: orbit").arg(orbitWords())
            : root.pinchMode ? tr("Pinch: drag the cloth to pull it  ·  %1: orbit  ·  %2: pan  ·  %3: zoom  ·  %4: dolly").arg(orbitWords()).arg(panWords(true)).arg(zoomWords()).arg(dollyWords())
            : root.ripMode ? tr("Rip: drag across a piece of cloth to tear it  ·  Shift: straight tear  ·  %1: orbit  ·  %2: pan  ·  %3: zoom  ·  %4: dolly").arg(orbitWords()).arg(panWords(false)).arg(zoomWords()).arg(dollyWords())
                            : tr("%1: orbit  ·  %2: pan  ·  %3: zoom  ·  %4: dolly  ·  Click: select  ·  Right-click: Edit menu  ·  Handles: move / rotate / scale (Q W E R)  ·  Shift: snap").arg(orbitWords()).arg(panWords(true)).arg(zoomWords()).arg(dollyWords())
    }
    Label {
        id: rendererLabel
        anchors { right: parent.right; bottom: parent.bottom; margins: 8 }
        opacity: 0.55
        font.pixelSize: 11
        text: App.renderer
    }
}
