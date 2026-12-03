import QtQuick
import QtQuick.Controls
import QtQuick.Dialogs
import QtQuick.Layouts
import QtCore

// Preferences, one page per topic: language and units, themes, the 3D viewport, MakeHuman, textures, and keyboard shortcuts.
AppDialog {
    id: root
    title: tr("Preferences")
    modal: true
    anchors.centerIn: parent
    width: 820
    height: 560
    standardButtons: Dialog.Save | Dialog.Cancel
    // Escape would close the dialog; while listening for a key it is the key being chosen, or cancels the choice.
    closePolicy: recording ? Popup.NoAutoClose : Popup.CloseOnEscape

    // Set while the Keyboard page waits for a key, so the key does not also run its command.
    readonly property bool recording: keyboard.recordingRow >= 0
    readonly property int keyboardRowCount: keyModel.count
    readonly property var pages: ["General", "Themes", "Viewport", "MakeHuman", "Textures", "Keyboard"]
    readonly property var pageTitles: [tr("General"), tr("Themes"), tr("Viewport"), tr("MakeHuman"), tr("Textures"), tr("Keyboard")]
    // [{code, name}], each language named in itself.
    readonly property var languages: JSON.parse(App.languagesJson())
    property int page: 0
    // The theme the radios show; PreviewTheme applies it as soon as a radio is clicked, Cancel puts the saved one back.
    property string themeChoice: "default"
    function openPage(name) { page = Math.max(0, pages.indexOf(name)); open() }
    function chooseTheme(key) {
        themeChoice = key
        App.previewTheme(key)
    }
    function syncTheme() {
        themeDefault.checked = themeChoice === "default"
        themeLight.checked = themeChoice === "light"
        themeHcDark.checked = themeChoice === "hcdark"
        themeHcLight.checked = themeChoice === "hclight"
        themeCustom.checked = themeChoice === "custom"
    }

    function load() {
        userFolder.text = App.settingMakeHumanUserFolder
        baseMesh.text = App.settingMakeHumanBaseMesh
        command.text = App.settingMakeHumanCommand
        author.text = App.settingAuthor
        license.editText = App.settingMakeHumanLicense
        license.currentIndex = license.find(App.settingMakeHumanLicense)
        renderer.currentIndex = Math.max(0, ["auto", "gpu", "cpu"].indexOf(App.settingRenderer))
        resolution.currentIndex = Math.max(0, resolution.model.indexOf(App.settingTextureResolution))
        language.currentIndex = Math.max(0, languages.findIndex(l => l.code === App.settingLanguage))
        units.currentIndex = App.settingUnits === "imperial" ? 1 : 0
        sensitivity.value = Math.round(App.mouseSensitivity * 100)
        shownImperial = units.currentIndex === 1
        showLength(gridSize, App.gridSizeCm)
        showLength(snapStep, App.snapStepCm)
        showLength(pinchRadius, App.pinchRadiusCm)
        themeChoice = App.themeChoice
        syncTheme()
        keyboard.load()
    }

    // The grid size and snap step are typed in the units chosen in this dialog and stored in centimetres.
    property bool shownImperial: false
    readonly property real unitCm: shownImperial ? 2.54 : 1
    function showLength(field, cm) {
        field.value = Number((cm / unitCm).toFixed(shownImperial ? 3 : 2))
        field.text = field.shown(field.value)
    }
    function typedCm(field) { const v = Number(field.text); return isNaN(v) ? 0 : v * unitCm }
    function unitsChosen(imperial) {
        // Keep the lengths the same when the units change, except that the default becomes the new default.
        const convert = (field) => {
            const cm = typedCm(field), wasDefault = Math.abs(cm - (shownImperial ? 10.16 : 10)) < 0.01
            return wasDefault ? (imperial ? 10.16 : 10) : cm
        }
        const grid = convert(gridSize), snap = convert(snapStep)
        const pinch = typedCm(pinchRadius)
        shownImperial = imperial
        showLength(gridSize, grid)
        showLength(snapStep, snap)
        showLength(pinchRadius, pinch)
    }

    onAboutToShow: load()
    onClosed: keyboard.recordingRow = -1
    onRejected: App.revertTheme()
    onAccepted: {
        App.savePreferences(userFolder.text, baseMesh.text, command.text,
                            ["auto", "gpu", "cpu"][renderer.currentIndex], resolution.model[resolution.currentIndex], author.text,
                            license.editText, units.currentIndex === 1 ? "imperial" : "metric", typedCm(gridSize), typedCm(snapStep),
                            typedCm(pinchRadius), languages[language.currentIndex].code, sensitivity.value / 100)
        App.saveKeyBindings(JSON.stringify(keyboard.chosen()))
        App.saveTheme(themeChoice)
    }

    component Note: Label {
        Layout.fillWidth: true
        wrapMode: Text.WordWrap
        opacity: 0.6
        font.pixelSize: 11
    }

    RowLayout {
        anchors.fill: parent
        spacing: 12

        // Topics down the side.
        ListView {
            id: topics
            Layout.preferredWidth: 150
            Layout.fillHeight: true
            model: root.pages
            currentIndex: root.page
            interactive: false
            delegate: ItemDelegate {
                required property string modelData
                required property int index
                width: ListView.view.width
                text: root.pageTitles[index]
                highlighted: ListView.isCurrentItem
                onClicked: root.page = index
            }
        }
        Rectangle { Layout.fillHeight: true; implicitWidth: 1; color: palette.mid }

        StackLayout {
            Layout.fillWidth: true
            Layout.fillHeight: true
            currentIndex: root.page

            // ---------------------------------------------------------- General
            ColumnLayout {
                spacing: 14
                GroupBox {
                    title: tr("Language")
                    Layout.fillWidth: true
                    GridLayout {
                        anchors.fill: parent
                        columns: 2
                        columnSpacing: 8
                        rowSpacing: 8
                        Label { text: tr("Interface language") }
                        ComboBox {
                            id: language
                            Layout.fillWidth: true
                            model: root.languages.map(l => l.name)
                        }
                        Note {
                            Layout.columnSpan: 2
                            text: tr("Menus, panels and messages change when you press Save. Garments and pieces you add afterwards get names in this language; names that already exist stay as they are.")
                        }
                    }
                }
                GroupBox {
                    title: tr("Units")
                    Layout.fillWidth: true
                    GridLayout {
                        anchors.fill: parent
                        columns: 2
                        columnSpacing: 8
                        rowSpacing: 8
                        Label { text: tr("Measurements") }
                        ComboBox {
                            id: units
                            Layout.fillWidth: true
                            model: [tr("Metric (cm, m, g/m²)"), tr("Imperial (in, oz/yd²)")]
                            onActivated: root.unitsChosen(currentIndex === 1)
                        }
                        Note {
                            Layout.columnSpan: 2
                            text: tr("Changes the units shown and typed in the interface. Garment files and exports are not affected.")
                        }
                    }
                }
                GroupBox {
                    title: tr("Session Logs")
                    Layout.fillWidth: true
                    ColumnLayout {
                        anchors.fill: parent
                        spacing: 8
                        Note {
                            text: tr("A log is kept for every session to help diagnose problems. Logs stay on this computer and are not sent anywhere.")
                        }
                        Note {
                            text: tr("A new plain text file with the date and time in its name is written to this folder at every launch:")
                        }
                        RowLayout {
                            spacing: 8
                            Label { text: tr("Logs folder"); opacity: 0.75 }
                            Label {
                                id: logsFolder
                                Layout.fillWidth: true
                                text: App.logsFolder
                                opacity: 0.75
                                elide: Text.ElideMiddle
                                ToolTip.visible: folderHover.hovered
                                ToolTip.text: text
                                HoverHandler { id: folderHover }
                            }
                            Button {
                                text: tr("Open Logs Folder")
                                onClicked: App.openLogsFolder()
                            }
                        }
                    }
                }
                Item { Layout.fillHeight: true }
            }

            // ---------------------------------------------------------- Themes
            ColumnLayout {
                spacing: 14
                GroupBox {
                    title: tr("Preset")
                    Layout.fillWidth: true
                    ColumnLayout {
                        anchors.fill: parent
                        spacing: 6
                        ButtonGroup { id: themePresets }
                        RadioButton {
                            id: themeDefault
                            text: tr("Default")
                            ButtonGroup.group: themePresets
                            onClicked: root.chooseTheme("default")
                        }
                        RadioButton {
                            id: themeLight
                            text: tr("Light")
                            ButtonGroup.group: themePresets
                            onClicked: root.chooseTheme("light")
                        }
                        RadioButton {
                            id: themeHcDark
                            text: tr("High Contrast Dark")
                            ButtonGroup.group: themePresets
                            onClicked: root.chooseTheme("hcdark")
                        }
                        RadioButton {
                            id: themeHcLight
                            text: tr("High Contrast Light")
                            ButtonGroup.group: themePresets
                            onClicked: root.chooseTheme("hclight")
                        }
                        RadioButton {
                            id: themeCustom
                            text: App.customThemeName !== "" ? tr("Custom (%1)").arg(App.customThemeName) : tr("Custom")
                            enabled: App.hasCustomTheme
                            ButtonGroup.group: themePresets
                            onClicked: root.chooseTheme("custom")
                        }
                    }
                }
                GroupBox {
                    title: tr("Custom Theme")
                    Layout.fillWidth: true
                    ColumnLayout {
                        anchors.fill: parent
                        spacing: 8
                        RowLayout {
                            spacing: 8
                            Button { text: tr("Save Theme…"); onClicked: saveThemeDialog.open() }
                            Button { text: tr("Load Theme…"); onClicked: loadThemeDialog.open() }
                        }
                        Note {
                            text: tr("A theme is a small JSON file of colours: load one to use it, or edit a saved file in a text editor and load it again. The chosen theme is remembered the next time Seamstress is opened.")
                        }
                        Note {
                            text: tr("The themes folder holds example-theme.json, which lists every colour, and a README describing each one. Copy the example to start your own.")
                        }
                        RowLayout {
                            spacing: 8
                            Label { text: tr("Themes folder"); opacity: 0.75 }
                            Label {
                                Layout.fillWidth: true
                                text: App.themesFolder
                                opacity: 0.75
                                elide: Text.ElideMiddle
                                ToolTip.visible: themesHover.hovered
                                ToolTip.text: text
                                HoverHandler { id: themesHover }
                            }
                            Button {
                                text: tr("Open Themes Folder")
                                onClicked: App.openThemesFolder()
                            }
                        }
                    }
                }
                Item { Layout.fillHeight: true }
            }

            // ---------------------------------------------------------- Viewport
            ColumnLayout {
                spacing: 14
                GroupBox {
                    title: tr("3D Viewport")
                    Layout.fillWidth: true
                    GridLayout {
                        anchors.fill: parent
                        columns: 2
                        columnSpacing: 8
                        rowSpacing: 8
                        Label { text: tr("Renderer") }
                        ComboBox {
                            id: renderer
                            Layout.fillWidth: true
                            model: [tr("Automatic (GPU, falls back to CPU)"), tr("GPU"), tr("CPU (software rendering)")]
                        }
                        Label { text: tr("Currently using") }
                        Label { text: App.renderer; opacity: 0.75 }
                        Label { text: tr("Mouse Sensitivity") }
                        RowLayout {
                            Slider {
                                id: sensitivity
                                Layout.fillWidth: true
                                from: 25
                                to: 300
                                stepSize: 5
                                snapMode: Slider.SnapAlways
                            }
                            Label {
                                text: Math.round(sensitivity.value) + "%"
                                opacity: 0.7
                                Layout.preferredWidth: 40
                                horizontalAlignment: Text.AlignRight
                            }
                        }
                        Note {
                            Layout.columnSpan: 2
                            text: tr("How fast the camera follows the mouse in the 3D view when you drag to orbit, pan or dolly. 100% is the usual speed.")
                        }
                        Label { text: tr("Pinch size") }
                        RowLayout {
                            NumberField {
                                id: pinchRadius
                                implicitWidth: 90
                                from: App.minPinchRadiusCm / root.unitCm
                                to: App.maxPinchRadiusCm / root.unitCm
                                decimals: root.shownImperial ? 2 : 1
                                step: root.shownImperial ? 0.25 : 0.5
                            }
                            Label { text: root.shownImperial ? "in" : "cm"; opacity: 0.7 }
                        }
                        Note {
                            Layout.columnSpan: 2
                            text: tr("How much cloth around the cursor Pinch holds. Smaller holds less cloth for finer control; larger holds more to smooth a broad area.")
                        }
                        Note {
                            Layout.columnSpan: 2
                            text: tr("A renderer change takes effect the next time Seamstress starts.")
                        }
                    }
                }
                GroupBox {
                    title: tr("Grid and Snapping")
                    Layout.fillWidth: true
                    GridLayout {
                        anchors.fill: parent
                        columns: 2
                        columnSpacing: 8
                        rowSpacing: 8
                        Label { text: tr("Grid size") }
                        RowLayout {
                            NumberField {
                                id: gridSize
                                implicitWidth: 90
                                from: 0
                                decimals: root.shownImperial ? 3 : 2
                                step: root.shownImperial ? 0.25 : 0.5
                            }
                            Label { text: root.shownImperial ? "in" : "cm"; opacity: 0.7 }
                            Label { text: tr("One square of the 3D ground grid."); opacity: 0.6; font.pixelSize: 11; Layout.leftMargin: 8 }
                        }
                        Label { text: tr("Snap step") }
                        RowLayout {
                            NumberField {
                                id: snapStep
                                implicitWidth: 90
                                from: 0
                                decimals: root.shownImperial ? 3 : 2
                                step: root.shownImperial ? 0.25 : 0.5
                            }
                            Label { text: root.shownImperial ? "in" : "cm"; opacity: 0.7 }
                            Label { text: tr("Hold Shift while dragging a 3D move arrow to snap to this."); opacity: 0.6; font.pixelSize: 11; Layout.leftMargin: 8 }
                        }
                        Note {
                            Layout.columnSpan: 2
                            text: tr("The 2D grid sizes itself to the zoom; Shift snaps points and pieces to its smallest squares.")
                        }
                    }
                }
                Item { Layout.fillHeight: true }
            }

            // ---------------------------------------------------------- MakeHuman
            ColumnLayout {
                spacing: 14
                GroupBox {
                    title: tr("MakeHuman")
                    Layout.fillWidth: true
                    GridLayout {
                        anchors.fill: parent
                        columns: 3
                        columnSpacing: 8
                        rowSpacing: 8

                        Label { text: tr("User data folder") }
                        TextField { id: userFolder; Layout.fillWidth: true; selectByMouse: true; placeholderText: tr("e.g. ~/makehuman/v1py3") }
                        Button { text: tr("Browse…"); onClicked: folderDialog.open() }

                        Label { text: tr("Base mesh") }
                        TextField { id: baseMesh; Layout.fillWidth: true; selectByMouse: true; placeholderText: "…/data/3dobjs/base.obj" }
                        Button { text: tr("Browse…"); onClicked: meshDialog.open() }

                        Label { text: tr("Launch command") }
                        TextField { id: command; Layout.fillWidth: true; selectByMouse: true; placeholderText: tr("optional, e.g. python3 /opt/makehuman/makehuman.py") }
                        Item {}

                        Label { text: tr("Author name") }
                        TextField { id: author; Layout.fillWidth: true; selectByMouse: true; placeholderText: tr("%1 (your login name) when empty").arg(App.defaultAuthor) }
                        Item {}

                        Label { text: tr("License") }
                        // Pick a common licence or type any other.
                        ComboBox {
                            id: license
                            Layout.fillWidth: true
                            editable: true
                            model: App.makeHumanLicenses().split("|")
                        }
                        Item {}

                        Item {}
                        RowLayout {
                            Layout.columnSpan: 2
                            Button {
                                text: tr("Detect Automatically")
                                onClicked: {
                                    status.text = App.detectMakeHuman() ? tr("Found a MakeHuman installation.") : tr("No MakeHuman installation found in the usual places.")
                                    userFolder.text = App.settingMakeHumanUserFolder
                                    baseMesh.text = App.settingMakeHumanBaseMesh
                                }
                            }
                            Label { id: status; opacity: 0.75; Layout.fillWidth: true; elide: Text.ElideRight }
                        }

                        Note {
                            Layout.columnSpan: 3
                            text: tr("“Send to MakeHuman” writes garments into <user data folder>/data/clothes and fits them to the base mesh. If a launch command is set, MakeHuman is started after sending when it is not already running. The author and license are written into every asset sent, and MakeHuman shows them in its clothes library. CC0 lets anyone use the asset freely; the CC-BY licenses ask for credit, and SA, NC and ND add share-alike, non-commercial and no-derivatives conditions.")
                        }
                    }
                }
                Item { Layout.fillHeight: true }
            }

            // ---------------------------------------------------------- Textures
            ColumnLayout {
                spacing: 14
                GroupBox {
                    title: tr("Textures")
                    Layout.fillWidth: true
                    GridLayout {
                        anchors.fill: parent
                        columns: 3
                        columnSpacing: 8
                        rowSpacing: 8
                        Label { text: tr("Texture size for texel density") }
                        ComboBox { id: resolution; model: [512, 1024, 2048, 4096, 8192]; implicitWidth: 120 }
                        Label { text: "px"; opacity: 0.7; Layout.fillWidth: true }
                        Note {
                            Layout.columnSpan: 3
                            text: tr("The UV layout and the Properties panel report texel density (pixels per cm or inch) for a texture this size.")
                        }
                    }
                }
                Item { Layout.fillHeight: true }
            }

            // ---------------------------------------------------------- Keyboard
            ColumnLayout {
                id: keyboard
                spacing: 8

                // Row being given a new key, or -1.
                property int recordingRow: -1
                property var conflicts: []
                // Shared column widths so the header, commands, shortcut tags and actions line up.
                readonly property int nameWidth: 180
                readonly property int addWidth: 96
                readonly property int iconWidth: 26

                function load() {
                    keyModel.clear()
                    for (const b of JSON.parse(App.keyBindingsJson()))
                        keyModel.append({ cid: b.id, group: b.group, name: b.name, keys: b.keys.join("\n"),
                                          defaults: b.defaults.join("\n"), keyboardInput: b.keyboard, mouse: b.mouse, wheel: b.wheel })
                    recordingRow = -1
                    search.text = ""
                    check()
                }
                function chosen() {
                    const map = {}
                    for (let i = 0; i < keyModel.count; i++) {
                        const row = keyModel.get(i)
                        map[row.cid] = row.keys === "" ? [] : row.keys.split("\n")
                    }
                    return map
                }
                function check() { conflicts = JSON.parse(App.keyConflicts(JSON.stringify(chosen()))) }
                function clashes(keys) {
                    if (keys === "")
                        return false
                    const list = keys.split("\n")
                    return conflicts.some(c => list.indexOf(c.key) >= 0)
                }
                function setKeys(row, keys) {
                    keyModel.setProperty(row, "keys", keys)
                    check()
                }
                function addKey(row, key) {
                    const current = keyModel.get(row).keys
                    const list = current === "" ? [] : current.split("\n")
                    if (list.indexOf(key) < 0)
                        list.push(key)
                    setKeys(row, list.join("\n"))
                }
                function removeKey(row, key) {
                    const current = keyModel.get(row).keys
                    const list = current === "" ? [] : current.split("\n")
                    setKeys(row, list.filter(k => k !== key).join("\n"))
                }
                function listenText(row) {
                    if (row.keyboardInput)
                        return root.tr("Press a key or button…")
                    if (row.mouse && row.wheel)
                        return root.tr("Press a mouse button or wheel…")
                    if (row.wheel)
                        return root.tr("Press the scroll wheel…")
                    return root.tr("Press a mouse button…")
                }

                // A key press written the way Qt reads shortcuts, with the modifiers in a fixed order; "" for a
                // modifier on its own.
                function keyName(e) {
                    const named = {
                        [Qt.Key_Escape]: "Escape", [Qt.Key_Tab]: "Tab", [Qt.Key_Backtab]: "Tab", [Qt.Key_Backspace]: "Backspace",
                        [Qt.Key_Return]: "Return", [Qt.Key_Enter]: "Enter", [Qt.Key_Insert]: "Insert", [Qt.Key_Delete]: "Delete",
                        [Qt.Key_Home]: "Home", [Qt.Key_End]: "End", [Qt.Key_PageUp]: "PgUp", [Qt.Key_PageDown]: "PgDown",
                        [Qt.Key_Left]: "Left", [Qt.Key_Up]: "Up", [Qt.Key_Right]: "Right", [Qt.Key_Down]: "Down",
                        [Qt.Key_Space]: "Space",
                    }
                    let key
                    if (named[e.key] !== undefined)
                        key = named[e.key]
                    else if (e.key >= Qt.Key_F1 && e.key <= Qt.Key_F35)
                        key = "F" + (e.key - Qt.Key_F1 + 1)
                    else if (e.key > 0x20 && e.key < 0x7f)
                        key = String.fromCharCode(e.key).toUpperCase()
                    else
                        return ""
                    const parts = []
                    if (e.modifiers & Qt.ControlModifier) parts.push("Ctrl")
                    if (e.modifiers & Qt.AltModifier) parts.push("Alt")
                    if ((e.modifiers & Qt.ShiftModifier) || e.key === Qt.Key_Backtab) parts.push("Shift")
                    if (e.modifiers & Qt.MetaModifier) parts.push("Meta")
                    if ((e.modifiers & Qt.KeypadModifier) && e.key >= Qt.Key_0 && e.key <= Qt.Key_9) parts.push("Num")
                    parts.push(key)
                    return parts.join("+")
                }

                // A mouse button written the way the 3D view reads its orbit gestures: "MouseMiddle", or
                // "Ctrl+MouseLeft", with the modifiers in the same fixed order as the keys.
                function gestureName(button, modifiers) {
                    const buttonName = button === Qt.LeftButton ? "MouseLeft"
                        : button === Qt.MiddleButton ? "MouseMiddle"
                        : button === Qt.RightButton ? "MouseRight" : ""
                    if (buttonName === "")
                        return ""
                    const parts = []
                    if (modifiers & Qt.ControlModifier) parts.push("Ctrl")
                    if (modifiers & Qt.AltModifier) parts.push("Alt")
                    if (modifiers & Qt.ShiftModifier) parts.push("Shift")
                    if (modifiers & Qt.MetaModifier) parts.push("Meta")
                    parts.push(buttonName)
                    return parts.join("+")
                }

                // A wheel turn written the way the viewports read zoom gestures, with the modifiers in the same
                // fixed order as the keys.
                function wheelName(deltaY, modifiers) {
                    const main = deltaY > 0 ? "WheelUp" : deltaY < 0 ? "WheelDown" : ""
                    if (main === "")
                        return ""
                    const parts = []
                    if (modifiers & Qt.ControlModifier) parts.push("Ctrl")
                    if (modifiers & Qt.AltModifier) parts.push("Alt")
                    if (modifiers & Qt.ShiftModifier) parts.push("Shift")
                    if (modifiers & Qt.MetaModifier) parts.push("Meta")
                    parts.push(main)
                    return parts.join("+")
                }

                RowLayout {
                    Layout.fillWidth: true
                    TextField {
                        id: search
                        Layout.fillWidth: true
                        selectByMouse: true
                        placeholderText: tr("Search commands or keys")
                    }
                    Button {
                        text: tr("Reset All")
                        onClicked: {
                            for (let i = 0; i < keyModel.count; i++)
                                keyModel.setProperty(i, "keys", keyModel.get(i).defaults)
                            keyboard.recordingRow = -1
                            keyboard.check()
                        }
                    }
                }

                RowLayout {
                    Layout.fillWidth: true
                    Layout.leftMargin: 8
                    spacing: 6
                    Label {
                        Layout.preferredWidth: keyboard.nameWidth
                        text: tr("Command")
                        font.pixelSize: 11
                        opacity: 0.55
                    }
                    Label {
                        Layout.fillWidth: true
                        text: tr("Shortcuts")
                        font.pixelSize: 11
                        opacity: 0.55
                    }
                    Item { Layout.preferredWidth: keyboard.addWidth }
                    Item { Layout.preferredWidth: keyboard.iconWidth }
                    Item { Layout.preferredWidth: keyboard.iconWidth }
                }

                ListModel { id: keyModel }

                ListView {
                    id: keyList
                    Layout.fillWidth: true
                    Layout.fillHeight: true
                    clip: true
                    model: keyModel
                    boundsBehavior: Flickable.StopAtBounds
                    ScrollBar.vertical: ScrollBar {}
                    section.property: "group"
                    section.delegate: Label {
                        required property string section
                        visible: search.text === ""
                        height: visible ? implicitHeight : 0
                        text: section
                        font.bold: true
                        topPadding: 8
                        bottomPadding: 2
                    }

                    delegate: Item {
                        id: keyRow
                        required property int index
                        required property string name
                        required property string keys
                        required property string defaults
                        required property bool keyboardInput
                        required property bool mouse
                        required property bool wheel
                        readonly property var keyList: keys === "" ? [] : keys.split("\n")
                        readonly property string query: search.text.trim().toLowerCase()
                        readonly property bool matches: query === "" || name.toLowerCase().indexOf(query) >= 0
                                                        || keys.toLowerCase().split("\n").some(k => k === query || k.indexOf(query) >= 0)
                        readonly property bool listening: keyboard.recordingRow === index
                        width: ListView.view.width - 12
                        height: matches ? Math.max(32, keyFlow.implicitHeight + 10) : 0
                        visible: matches

                        RowLayout {
                            anchors.fill: parent
                            anchors.leftMargin: 8
                            spacing: 6
                            Label {
                                Layout.preferredWidth: keyboard.nameWidth
                                Layout.maximumWidth: keyboard.nameWidth
                                text: keyRow.name
                                elide: Text.ElideRight
                            }
                            // Each key or gesture is removed on its own; the button adds another.
                            Flow {
                                id: keyFlow
                                Layout.fillWidth: true
                                Layout.preferredHeight: implicitHeight
                                spacing: 4
                                Label {
                                    visible: keyRow.keyList.length === 0
                                    text: "—"
                                    opacity: 0.6
                                    font.pixelSize: 11
                                }
                                Repeater {
                                    model: keyRow.keyList
                                    delegate: ToolButton {
                                        id: keyChip
                                        required property string modelData
                                        implicitHeight: 24
                                        leftPadding: 7
                                        rightPadding: 7
                                        topPadding: 0
                                        bottomPadding: 0
                                        Accessible.name: tr("Remove %1").arg(modelData)
                                        background: Rectangle {
                                            radius: 4
                                            border.width: 1
                                            color: keyChip.down ? palette.mid : keyChip.hovered ? palette.midlight : palette.button
                                            border.color: keyboard.clashes(keyChip.modelData) ? App.themeDangerText
                                                        : keyChip.activeFocus ? palette.highlight : palette.mid
                                        }
                                        contentItem: RowLayout {
                                            spacing: 5
                                            Label {
                                                text: keyChip.modelData
                                                font.pixelSize: 11
                                                color: keyboard.clashes(keyChip.modelData) ? App.themeDangerText : palette.buttonText
                                            }
                                            Label {
                                                text: "×"
                                                font.pixelSize: 11
                                                opacity: 0.6
                                                color: keyboard.clashes(keyChip.modelData) ? App.themeDangerText : palette.buttonText
                                            }
                                        }
                                        onClicked: { keyboard.recordingRow = -1; keyboard.removeKey(keyRow.index, modelData) }
                                        ToolTip.visible: hovered
                                        ToolTip.delay: 500
                                        ToolTip.text: tr("Remove %1").arg(modelData)
                                    }
                                }
                            }
                            // Click, then press the new key. Escape stops listening without a change.
                            Button {
                                id: keyButton
                                Layout.preferredWidth: keyboard.addWidth
                                font.pixelSize: 11
                                text: keyRow.listening ? keyboard.listenText(keyRow) : tr("Add key…")
                                highlighted: keyRow.listening
                                onClicked: {
                                    keyboard.recordingRow = keyRow.listening ? -1 : keyRow.index
                                    if (keyboard.recordingRow >= 0)
                                        keyButton.forceActiveFocus()
                                }
                                Keys.onPressed: (e) => {
                                    if (!keyRow.listening)
                                        return
                                    e.accepted = true
                                    if (e.key === Qt.Key_Escape && e.modifiers === Qt.NoModifier) {
                                        keyboard.recordingRow = -1
                                        return
                                    }
                                    if (!keyRow.keyboardInput)
                                        return
                                    const name = keyboard.keyName(e)
                                    if (name === "")
                                        return
                                    keyboard.addKey(keyRow.index, name)
                                    keyboard.recordingRow = -1
                                }
                                // While listening, a mouse button or wheel can be the new binding too. The press
                                // is taken here so the button's own click does not stop the listening.
                                MouseArea {
                                    anchors.fill: parent
                                    acceptedButtons: Qt.LeftButton | Qt.MiddleButton | Qt.RightButton
                                    onPressed: (e) => {
                                        if (!keyRow.listening) {
                                            // The plain click that starts the listening, as the button's click did.
                                            keyboard.recordingRow = keyRow.index
                                            keyButton.forceActiveFocus()
                                            return
                                        }
                                        if (e.button === Qt.LeftButton && e.modifiers === Qt.NoModifier) {
                                            keyboard.recordingRow = -1      // a plain click still cancels the listening
                                            return
                                        }
                                        if (!keyRow.mouse)
                                            return
                                        const name = keyboard.gestureName(e.button, e.modifiers)
                                        if (name !== "") {
                                            keyboard.addKey(keyRow.index, name)
                                            keyboard.recordingRow = -1
                                        }
                                    }
                                    onWheel: (e) => {
                                        if (!keyRow.listening || !keyRow.wheel) {
                                            e.accepted = false
                                            return
                                        }
                                        const name = keyboard.wheelName(e.angleDelta.y, e.modifiers)
                                        if (name === "")
                                            return
                                        e.accepted = true
                                        keyboard.addKey(keyRow.index, name)
                                        keyboard.recordingRow = -1
                                    }
                                }
                                onActiveFocusChanged: if (!activeFocus && keyRow.listening) keyboard.recordingRow = -1
                                ToolTip.visible: hovered && !keyRow.listening
                                ToolTip.delay: 500
                                ToolTip.text: tr("Click, then press a key, mouse button or wheel (Escape cancels)")
                            }
                            ToolButton {
                                Layout.preferredWidth: keyboard.iconWidth
                                text: "✕"
                                font.pixelSize: 13
                                enabled: keyRow.keys !== ""
                                onClicked: { keyboard.recordingRow = -1; keyboard.setKeys(keyRow.index, "") }
                                ToolTip.visible: hovered
                                ToolTip.delay: 500
                                ToolTip.text: tr("No key")
                            }
                            ToolButton {
                                Layout.preferredWidth: keyboard.iconWidth
                                text: "↺"
                                font.pixelSize: 13
                                enabled: keyRow.keys !== keyRow.defaults
                                onClicked: { keyboard.recordingRow = -1; keyboard.setKeys(keyRow.index, keyRow.defaults) }
                                ToolTip.visible: hovered
                                ToolTip.delay: 500
                                ToolTip.text: keyRow.defaults === "" ? root.tr("Default: no key") : root.tr("Default: %1").arg(keyRow.defaults.split("\n").join(", "))
                            }
                        }
                    }
                }

                Label {
                    Layout.fillWidth: true
                    visible: keyboard.conflicts.length > 0
                    wrapMode: Text.WordWrap
                    color: App.themeDangerText
                    font.pixelSize: 11
                    text: keyboard.conflicts.map(c => tr("%1 is used by %2.").arg(c.key).arg(c.names.join(tr(" and ")))).join("  ")
                          + "  " + tr("A shortcut given to two commands is used by more than one; remove it from one of them.")
                }
                Note { text: tr("Mouse-button shortcuts work anywhere; a right-button shortcut replaces the right-click menu. Wheel shortcuts zoom the view under the pointer.") }
                Note { text: tr("Changes take effect when you press Save.") }
            }
        }
    }

    FolderDialog {
        id: folderDialog
        title: tr("MakeHuman User Data Folder")
        onAccepted: userFolder.text = App.pathFromUrl(selectedFolder.toString())
    }
    FileDialog {
        id: meshDialog
        title: tr("MakeHuman Base Mesh (base.obj)")
        nameFilters: ["Wavefront OBJ (*.obj)"]
        onAccepted: baseMesh.text = App.pathFromUrl(selectedFile.toString())
    }
    FileDialog {
        id: saveThemeDialog
        title: tr("Save Theme")
        fileMode: FileDialog.SaveFile
        nameFilters: [tr("Seamstress themes") + " (*.json)"]
        currentFolder: App.themesFolderUrl
        currentFile: currentFolder + "/" + (App.customThemeName !== "" ? App.fileName(App.customThemeName) : "seamstress-theme") + ".json"
        onAccepted: App.saveThemeFile(selectedFile.toString())
    }
    FileDialog {
        id: loadThemeDialog
        title: tr("Load Theme")
        fileMode: FileDialog.OpenFile
        nameFilters: [tr("Seamstress themes") + " (*.json)"]
        currentFolder: App.themesFolderUrl
        onAccepted: {
            App.loadThemeFile(selectedFile.toString())
            root.themeChoice = App.themeChoice
            root.syncTheme()
        }
    }
}
