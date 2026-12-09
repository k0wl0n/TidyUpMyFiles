import TidyUpMyFilesCore
import SwiftUI

enum RuleSelection: Hashable {
    case folder(UUID)
    case rule(folder: UUID, rule: UUID)

    var folderID: UUID {
        switch self {
        case .folder(let id), .rule(let id, _): return id
        }
    }
}

struct RulesTab: View {
    @EnvironmentObject private var model: AppModel
    @State private var selection: RuleSelection?
    /// The selected folder's path, to find it again after rules.yaml is reloaded (which gives every folder a new id).
    @State private var selectedFolderPath: String?
    /// The folder whose preview rules "Make All Live" (right-click in the sidebar) asks about.
    @State private var folderToMakeLive: WatchedFolder?
    /// Where the gallery adds ready-made rules; nil means each rule's usual folder.
    @State private var galleryTarget: String?

    var body: some View {
        HStack(spacing: 14) {
            sidebar
                .frame(width: 240)
                .background(RoundedRectangle(cornerRadius: 20, style: .continuous).fill(Theme.cardFill))
                .overlay(RoundedRectangle(cornerRadius: 20, style: .continuous).stroke(Theme.cardStroke))
                .clipShape(RoundedRectangle(cornerRadius: 20, style: .continuous))
            detail
                .frame(maxWidth: .infinity, maxHeight: .infinity)
                .onAppear(perform: stageRuleEditor)
                .background(RoundedRectangle(cornerRadius: 20, style: .continuous).fill(Theme.cardFill))
                .overlay(RoundedRectangle(cornerRadius: 20, style: .continuous).stroke(Theme.cardStroke))
                .clipShape(RoundedRectangle(cornerRadius: 20, style: .continuous))
        }
        .onChange(of: selection) { _ in selectedFolderPath = selectedFolder?.path }
        .alert("Make all live?", isPresented: Binding(get: { folderToMakeLive != nil }, set: { if !$0 { folderToMakeLive = nil } }),
               presenting: folderToMakeLive) { folder in
            Button("Make Live") { model.makeFolderLive(folder.id) }
            Button("Cancel", role: .cancel) {}
        } message: { folder in
            Text(AppModel.makeAllLiveQuestion(count: folder.previewRuleCount,
                                              place: PathTools.abbreviate(PathTools.expandTilde(folder.path))))
        }
        .onChange(of: model.config) { _ in keepFolderAfterReload() }
    }

    /// "Make All Live in Scans", from the folder or any of its rules.
    private func makeAllLiveItem(_ folder: WatchedFolder) -> some View {
        Button("Make All Live in \(URL(fileURLWithPath: PathTools.expandTilde(folder.path)).lastPathComponent)") {
            folderToMakeLive = folder
        }
        .disabled(folder.previewRuleCount == 0)
    }

    /// The folder selected before a reload, now under its new id.
    private var reloadedFolder: WatchedFolder? {
        guard let path = selectedFolderPath else { return nil }
        return model.config.folders.first { $0.path == path }
    }

    private func keepFolderAfterReload() {
        if case .folder(let id) = selection, !model.config.folders.contains(where: { $0.id == id }), let same = reloadedFolder {
            selection = .folder(same.id)
        }
        selectedFolderPath = selectedFolder?.path
    }

    // MARK: Sidebar

    private var sidebar: some View {
        VStack(spacing: 0) {
            List(selection: $selection) {
                ForEach(model.config.folders) { folder in
                    Section {
                        ForEach(folder.rules) { rule in
                            RuleRow(rule: rule).tag(RuleSelection.rule(folder: folder.id, rule: rule.id))
                                .contextMenu { makeAllLiveItem(folder) }
                        }
                    } header: {
                        Label(folder.path, systemImage: folder.enabled ? "folder.fill" : "folder")
                            .foregroundStyle(folder.enabled ? .primary : .secondary)
                            .tag(RuleSelection.folder(folder.id))
                            .contentShape(Rectangle())
                            .onTapGesture { selection = .folder(folder.id) }
                            .accessibilityAddTraits(.isButton)
                            .contextMenu { makeAllLiveItem(folder) }
                    }
                }
            }
            .listStyle(.sidebar)
            .clearScrollBackground()
            .overlay {
                if model.config.folders.isEmpty {
                    VStack(spacing: 8) {
                        Image(systemName: "folder.badge.questionmark").font(.largeTitle).foregroundStyle(.secondary)
                        Text("No folders yet").font(.headline)
                        Text("Add a folder or a ready-made rule to start.").font(.caption).foregroundStyle(.secondary)
                            .multilineTextAlignment(.center)
                    }
                    .padding()
                }
            }

            Divider().overlay(Theme.cardStroke)
            HStack(spacing: 8) {
                Button { model.addFolder() } label: { Image(systemName: "folder.badge.plus") }
                    .help("Watch a folder")
                    .accessibilityLabel("Add folder")
                Button { addRule() } label: { Image(systemName: "plus") }
                    .help("New rule in the selected folder")
                    .accessibilityLabel("Add rule")
                    .disabled(selection == nil)
                Button { removeSelected() } label: { Image(systemName: "minus") }
                    .help("Remove the selected rule or folder")
                    .accessibilityLabel("Remove")
                    .disabled(selection == nil)
                Button { moveSelected(-1) } label: { Image(systemName: "arrow.up") }
                    .help("Higher priority")
                    .accessibilityLabel("Move rule up")
                Button { moveSelected(1) } label: { Image(systemName: "arrow.down") }
                    .help("Lower priority")
                    .accessibilityLabel("Move rule down")
                Spacer()
                templatesMenu
            }
            .buttonStyle(.borderless)
            .padding(8)
        }
    }

    private var templatesMenu: some View {
        Menu("Templates") {
            if let folder = selectedFolder {
                // Add ready-made rules to the folder that's selected, whatever their usual folder is.
                Section("Add to \(folder.path)") {
                    ForEach(Templates.all) { template in
                        let added = model.isInstalled(template, folderPath: folder.path)
                        Button(added ? "\(template.title) ✓" : template.title) { model.install(template, folderPath: folder.path) }
                            .disabled(added)
                    }
                }
            } else {
                ForEach(Templates.all) { template in
                    Menu(template.title) { AddToFolderItems(template: template) }
                }
            }
            Divider()
            Button("Add All Recommended") { model.installRecommended() }
                .disabled(model.missingRecommendedCount == 0)
        }
        .menuStyle(.borderlessButton)
        .fixedSize()
        .help("Add a ready-made rule to the selected folder")
    }

    private var selectedFolder: WatchedFolder? {
        guard let id = selection?.folderID else { return nil }
        return model.config.folders.first { $0.id == id }
    }

    // MARK: Detail

    @ViewBuilder
    private var detail: some View {
        switch selection {
        case .rule(let folderID, let ruleID):
            if let binding = ruleBinding(folderID, ruleID), let folder = model.config.folders.first(where: { $0.id == folderID }) {
                RuleEditor(rule: ShotScene.is("rule-live") ? Self.shownAsLive(binding) : binding, folder: folder)
                    .id(ruleID)
            } else {
                emptyState
            }
        case .folder(let folderID):
            // Falls back to the same folder by path, so the page (and its ticks) stays through a reload.
            if let binding = folderBinding(folderID) ?? reloadedFolder.flatMap({ folderBinding($0.id) }) {
                FolderDetail(folder: binding)
            } else {
                emptyState
            }
        case nil:
            emptyState
        }
    }

    private var emptyState: some View {
        ScrollView {
            VStack(alignment: .leading, spacing: 14) {
                Text("Tidy folders automatically").font(.system(size: 22, weight: .bold, design: .rounded))
                Text("Pick a folder to watch, then add rules: what to look for and what to do with it. New rules start in preview mode, so nothing moves until you say so. Nothing is ever deleted for good — removed files go to the Trash and every step can be undone.")
                    .foregroundStyle(.secondary)
                    .fixedSize(horizontal: false, vertical: true)
                HStack {
                    Button("Watch a Folder…") { model.addFolder() }
                        .buttonStyle(GradientButtonStyle(gradient: Theme.cool))
                    Button("Simulate All Folders") { model.simulateAll() }
                        .buttonStyle(GlassButtonStyle())
                        .disabled(model.config.folders.isEmpty)
                }
                HStack(alignment: .firstTextBaseline) {
                    Text("Ready-made rules").font(.headline)
                    Spacer()
                    galleryTargetPicker
                }
                .padding(.top, 8)
                Text(galleryTarget.map { "Each Add puts the rule in \($0). A rule can be used in as many folders as you like." }
                     ?? "Each rule goes to the folder it's made for. Use “Add to” to put rules in another folder — a rule can be in several folders.")
                    .font(.callout).foregroundStyle(.secondary)
                TemplateGrid(target: galleryTarget)
            }
            .padding(24)
            .frame(maxWidth: .infinity, alignment: .leading)
        }
    }

    private var galleryTargetPicker: some View {
        Menu {
            Button { galleryTarget = nil } label: { checkLabel("Each rule's usual folder", galleryTarget == nil) }
            if !model.config.folders.isEmpty {
                Section("Your folders") {
                    ForEach(model.config.folders) { folder in
                        Button { galleryTarget = folder.path } label: { checkLabel(folder.path, galleryTarget == folder.path) }
                    }
                }
            }
            Divider()
            Button("Another Folder…") { if let path = model.pickFolderForRules() { galleryTarget = path } }
        } label: {
            Label("Add to: \(galleryTarget ?? "usual folder")", systemImage: "folder")
        }
        .menuStyle(.borderlessButton)
        .fixedSize()
        .help("Choose which folder the Add buttons put rules in")
    }

    @ViewBuilder
    private func checkLabel(_ title: String, _ checked: Bool) -> some View {
        if checked { Label(title, systemImage: "checkmark") } else { Text(title) }
    }

    /// Screenshot scene "rule-editor": open a rule (TIDYUP_SHOT_RULE, else the first one).
    private func stageRuleEditor() {
        if ShotScene.is("rules-folder"), let folder = model.config.folders.last {
            selection = .folder(folder.id)
            return
        }
        guard ShotScene.is("rule-editor") || ShotScene.is("rule-live") else { return }
        let wanted = ProcessInfo.processInfo.environment["TIDYUP_SHOT_RULE"]
        for folder in model.config.folders {
            if let rule = folder.rules.first(where: { wanted == nil || $0.name == wanted }) {
                selection = .rule(folder: folder.id, rule: rule.id)
                return
            }
        }
    }

    /// Screenshot scene "rule-live": the rule as it looks switched to Live, without saving that change.
    private static func shownAsLive(_ binding: Binding<Rule>) -> Binding<Rule> {
        Binding(get: { var rule = binding.wrappedValue; rule.mode = .live; return rule }, set: { _ in })
    }

    // MARK: Editing helpers

    private func folderBinding(_ id: UUID) -> Binding<WatchedFolder>? {
        guard model.config.folders.contains(where: { $0.id == id }) else { return nil }
        return Binding(
            get: { model.config.folders.first(where: { $0.id == id }) ?? WatchedFolder(path: "") },
            set: { newValue in
                if let index = model.config.folders.firstIndex(where: { $0.id == id }) { model.config.folders[index] = newValue }
            })
    }

    private func ruleBinding(_ folderID: UUID, _ ruleID: UUID) -> Binding<Rule>? {
        guard let folder = model.config.folders.first(where: { $0.id == folderID }),
              folder.rules.contains(where: { $0.id == ruleID }) else { return nil }
        return Binding(
            get: {
                model.config.folders.first(where: { $0.id == folderID })?.rules.first(where: { $0.id == ruleID })
                    ?? Rule(name: "", condition: .all([]), actions: [])
            },
            set: { newValue in
                guard let f = model.config.folders.firstIndex(where: { $0.id == folderID }),
                      let r = model.config.folders[f].rules.firstIndex(where: { $0.id == ruleID }) else { return }
                model.config.folders[f].rules[r] = newValue
            })
    }

    private func addRule() {
        guard let folderID = selection?.folderID,
              let index = model.config.folders.firstIndex(where: { $0.id == folderID }) else { return }
        let rule = Rule(name: "New rule", condition: .all([.kind(.image)]),
                        actions: [.move(destination: "~/Pictures", createFolders: true, onConflict: .rename)])
        model.config.folders[index].rules.append(rule)
        selection = .rule(folder: folderID, rule: rule.id)
    }

    private func removeSelected() {
        switch selection {
        case .rule(let folderID, let ruleID):
            guard let f = model.config.folders.firstIndex(where: { $0.id == folderID }) else { return }
            model.config.folders[f].rules.removeAll { $0.id == ruleID }
            selection = .folder(folderID)
        case .folder(let folderID):
            model.config.folders.removeAll { $0.id == folderID }
            selection = nil
        case nil:
            break
        }
    }

    private func moveSelected(_ offset: Int) {
        guard case .rule(let folderID, let ruleID) = selection,
              let f = model.config.folders.firstIndex(where: { $0.id == folderID }),
              let r = model.config.folders[f].rules.firstIndex(where: { $0.id == ruleID }) else { return }
        let target = r + offset
        guard model.config.folders[f].rules.indices.contains(target) else { return }
        model.config.folders[f].rules.swapAt(r, target)
    }
}

struct RuleRow: View {
    let rule: Rule

    var body: some View {
        HStack {
            Image(systemName: rule.enabled ? "circle.fill" : "circle")
                .font(.system(size: 7))
                .foregroundStyle(rule.enabled ? Theme.done : .secondary)
                .accessibilityHidden(true)
            Text(rule.name).lineLimit(1).foregroundStyle(Theme.textPrimary)
            Spacer()
            Text(rule.mode == .live ? "Live" : "Preview")
                .font(.caption2.bold())
                .foregroundStyle(rule.mode == .live ? Theme.done : Theme.warning)
                .padding(.horizontal, 7).padding(.vertical, 2)
                .background(rule.mode == .live ? Theme.done.opacity(0.15) : Theme.warning.opacity(0.15), in: Capsule())
        }
        .accessibilityElement(children: .combine)
        .accessibilityLabel("\(rule.name), \(rule.enabled ? "on" : "off"), \(rule.mode == .live ? "live" : "preview only")")
    }
}

/// Ready-made rule cards in two columns; `target` nil adds each rule to its usual folder.
/// With a `selection`, the cards are ticked instead of added one by one (a folder's page).
struct TemplateGrid: View {
    let target: String?
    var selection: Binding<Set<String>>?

    var body: some View {
        LazyVGrid(columns: [GridItem(.flexible(), spacing: 12), GridItem(.flexible(), spacing: 12)], spacing: 12) {
            ForEach(Templates.all) { template in
                TemplateCard(template: template, target: target, selection: selection)
            }
        }
    }
}

struct TemplateCard: View {
    @EnvironmentObject private var model: AppModel
    let template: Templates.Template
    let target: String?
    var selection: Binding<Set<String>>?

    private var targetPath: String { target ?? template.folderPath }
    private var targetName: String { PathTools.abbreviate(PathTools.expandTilde(targetPath)) }
    /// The button names the folder only ("Add to Downloads"); its accessibility label and help have the full path.
    private var targetShortName: String { URL(fileURLWithPath: PathTools.expandTilde(targetPath)).lastPathComponent }
    private var addedHere: Bool { model.isInstalled(template, folderPath: targetPath) }
    private var isSelected: Bool { !addedHere && (selection?.wrappedValue.contains(template.id) ?? false) }

    private func toggle() {
        guard let selection, !addedHere else { return }
        if selection.wrappedValue.contains(template.id) {
            selection.wrappedValue.remove(template.id)
        } else {
            selection.wrappedValue.insert(template.id)
        }
    }

    private var stroke: Color {
        if addedHere { return Theme.done.opacity(0.45) }
        return isSelected ? Color.accentColor : Theme.cardStroke
    }

    var body: some View {
        let having = model.folders(having: template)
        VStack(alignment: .leading, spacing: 6) {
            GradientIcon(systemName: TemplateStyle.icon(template.id), gradient: TemplateStyle.gradient(template.id), size: 30)
            Text(template.title).font(.headline)
            // Short text (the folder page leaves out its own folder); the full one shows on hover.
            Text(selection == nil ? PathTools.withoutHome(TemplateText.detail(template, in: target)) : Templates.folderPageDetail(template))
                .font(.callout).foregroundStyle(.secondary)
                .lineLimit(2)
                .help(TemplateText.detail(template, in: target))
            if !having.isEmpty {
                FolderChips(paths: having.map(\.path))
                    .help(having.map(\.path).joined(separator: ", "))
            }
            Spacer(minLength: 0)
            HStack(spacing: 8) {
                if addedHere {
                    Label(target == nil ? "Added" : "Added here", systemImage: "checkmark.circle.fill")
                        .font(.callout.weight(.semibold))
                        .foregroundStyle(Theme.done)
                        .lineLimit(1)
                        .padding(.vertical, 8)
                        .accessibilityLabel("\(template.title) already added to \(targetName)")
                } else if selection == nil {
                    Button("Add to \(targetShortName)") { model.install(template, folderPath: targetPath) }
                        .buttonStyle(GradientButtonStyle())
                        .lineLimit(1)
                        .help("Add this rule to \(targetName) in preview mode")
                        .accessibilityLabel("Add \(template.title) to \(targetName)")
                }
                Menu {
                    AddToFolderItems(template: template)
                } label: {
                    Label(addedHere ? "Other folder" : "More", systemImage: "folder.badge.plus")
                }
                .menuStyle(.borderlessButton)
                .fixedSize()
                .help("Add this rule to another folder too")
            }
        }
        .padding(14)
        .frame(maxWidth: .infinity, minHeight: 150, alignment: .topLeading)
        .background(RoundedRectangle(cornerRadius: 16, style: .continuous).fill(Theme.cardFill))
        .overlay(RoundedRectangle(cornerRadius: 16, style: .continuous).stroke(stroke))
        .opacity(selection != nil && addedHere ? 0.6 : 1)
        .contentShape(RoundedRectangle(cornerRadius: 16, style: .continuous))
        // Clicking the card ticks it; the "More" menu takes its own clicks.
        .onTapGesture { toggle() }
        // Added after the tap gesture, so a click on the box is handled once, by the box. It is also the
        // keyboard and VoiceOver way to tick a card.
        .overlay(alignment: .topTrailing) {
            if selection != nil {
                Toggle(template.title, isOn: Binding(get: { addedHere || isSelected }, set: { _ in toggle() }))
                    .toggleStyle(.checkbox)
                    .labelsHidden()
                    .disabled(addedHere)
                    .padding(12)
                    .help(addedHere ? "Already in this folder" : "Tick to add this rule with the others")
            }
        }
    }
}

/// Menu items: add a template to its usual folder, any watched folder, or a folder picked now.
struct AddToFolderItems: View {
    @EnvironmentObject private var model: AppModel
    let template: Templates.Template

    var body: some View {
        Section("Add “\(template.title)” to") {
            let usual = PathTools.abbreviate(PathTools.expandTilde(template.folderPath))
            let paths = [usual] + model.config.folders.map(\.path).filter { PathTools.canonical(URL(fileURLWithPath: PathTools.expandTilde($0)))
                != PathTools.canonical(URL(fileURLWithPath: PathTools.expandTilde(usual))) }
            ForEach(paths, id: \.self) { path in
                let added = model.isInstalled(template, folderPath: path)
                Button(added ? "\(path) ✓" : path) { model.install(template, folderPath: path) }
                    .disabled(added)
            }
        }
        Divider()
        Button("Another Folder…") { model.installInPickedFolder(template) }
    }
}

/// "In ~/Downloads · ~/Documents": where a ready-made rule is already used.
struct FolderChips: View {
    let paths: [String]

    var body: some View {
        HStack(spacing: 6) {
            Image(systemName: "checkmark.circle.fill").foregroundStyle(Theme.done)
            // Folder names only ("In Downloads · Documents"); the accessibility label has the full paths.
            let names = paths.map { URL(fileURLWithPath: PathTools.expandTilde($0)).lastPathComponent }
            Text("In " + (names.prefix(3).joined(separator: " · ") + (names.count > 3 ? " +\(names.count - 3)" : "")))
                .lineLimit(1)
                .truncationMode(.middle)
        }
        .font(.caption.weight(.semibold))
        .foregroundStyle(Theme.textSecondary)
        .padding(.horizontal, 8).padding(.vertical, 3)
        .background(Theme.done.opacity(0.16), in: Capsule())
        .accessibilityLabel("Already used in \(paths.joined(separator: ", "))")
    }
}

enum TemplateText {
    /// The card's description, naming the folder the rule would be added to.
    static func detail(_ template: Templates.Template, in target: String?) -> String {
        guard let target, PathTools.canonical(URL(fileURLWithPath: PathTools.expandTilde(target)))
                != PathTools.canonical(URL(fileURLWithPath: PathTools.expandTilde(template.folderPath))) else { return template.detail }
        let place = PathTools.abbreviate(PathTools.expandTilde(target))
        return template.detail
            .replacingOccurrences(of: "in \(ScreenshotLocation.folderPath) (where your Mac saves them)", with: "in \(place)")
            .replacingOccurrences(of: "in Downloads", with: "in \(place)")
    }
}

struct FolderDetail: View {
    @EnvironmentObject private var model: AppModel
    @Binding var folder: WatchedFolder
    @State private var simulated: [PreviewItem] = []
    @State private var simulating = false
    @State private var selection: Set<String> = []
    @State private var confirmMakeLive = false

    /// Ticked rules not yet in this folder, in catalog order.
    private var chosen: [Templates.Template] {
        Templates.all.filter { selection.contains($0.id) && !model.isInstalled($0, folderPath: folder.path) }
    }

    private var addTitle: String {
        switch chosen.count {
        case 0: return "Add Rules"
        case 1: return "Add 1 Rule"
        case let count: return "Add \(count) Rules"
        }
    }

    var body: some View {
        ScrollView {
        VStack(alignment: .leading, spacing: 14) {
            HStack {
                TextField("Folder", text: $folder.path).textFieldStyle(.roundedBorder)
                Button("Choose…") {
                    if let path = AppModel.chooseFolder(startingAt: folder.path) { folder.path = path }
                }
            }
            Toggle("Watch this folder", isOn: $folder.enabled)
            Toggle("Include items in subfolders", isOn: $folder.includeSubfolders)
            Text("\(folder.rules.count) rule(s). Rules are checked top to bottom; the first match wins unless it says “continue matching”.")
                .foregroundStyle(.secondary)
            HStack {
                Button("Run Now") { model.runNow(folder) }
                    .buttonStyle(GradientButtonStyle())
                    .help("Handle what is already in the folder with the live rules")
                Button("Simulate") {
                    simulating = true
                    let snapshot = folder
                    Task {
                        simulated = await model.simulate(snapshot)
                        simulating = false
                    }
                }
                if simulating { ProgressView().controlSize(.small) }
            }
            if !simulated.isEmpty {
                Text("Would happen now (nothing changed yet)").font(.headline)
                VStack(alignment: .leading, spacing: 8) {
                    ForEach(simulated) { item in
                        VStack(alignment: .leading) {
                            Text(item.file.lastPathComponent)
                            Text("\(item.ruleName): \(item.summary)").font(.caption).foregroundStyle(.secondary)
                        }
                    }
                }
                Button("Send These to Preview") { model.previews += simulated.filter { new in !model.previews.contains { $0.id == new.id } } }
            }
            Text("Ready-made rules for \(URL(fileURLWithPath: PathTools.expandTilde(folder.path)).lastPathComponent)")
                .font(.headline).padding(.top, 10)
                .lineLimit(1)
                .help(folder.path)
            Text("Tick the rules you want, then Add. Rules already here show “Added here”; the same rule can also be used in other folders.")
                .font(.callout).foregroundStyle(.secondary)
                .fixedSize(horizontal: false, vertical: true)
            TemplateGrid(target: folder.path, selection: $selection)
        }
        .padding(20)
        }
        .safeAreaInset(edge: .bottom) { selectionBar }
        // Another folder forgets the ticks; the same folder after a reload (new id, same path) keeps them.
        .onChange(of: folder.path) { _ in selection = [] }
        .alert("Make all live?", isPresented: $confirmMakeLive) {
            Button("Make Live") { model.makeFolderLive(folder.id) }
            Button("Cancel", role: .cancel) {}
        } message: {
            Text(AppModel.makeAllLiveQuestion(count: folder.previewRuleCount,
                                              place: PathTools.abbreviate(PathTools.expandTilde(folder.path))))
        }
    }

    /// Always in view: turn this folder's preview rules live, or tick ready-made rules above and add them together.
    private var selectionBar: some View {
        HStack(spacing: 8) {
            if folder.previewRuleCount > 0 {
                Button("Make All Live (\(folder.previewRuleCount) in preview)") { confirmMakeLive = true }
                    .help("Turn every preview rule in this folder live (asks first)")
                    .padding(.trailing, 8)
            }
            Text("\(chosen.count) selected")
            Spacer()
            Button("Select All") {
                selection = Set(Templates.all.filter { !model.isInstalled($0, folderPath: folder.path) }.map(\.id))
            }
            .help("Tick every ready-made rule not yet in this folder")
            Button("Deselect All") { selection = [] }
            Button(addTitle) {
                let templates = chosen
                selection = []
                model.install(templates, folderPath: folder.path)
            }
            .buttonStyle(GradientButtonStyle())
            .disabled(chosen.isEmpty)
            .help("Add the ticked rules to this folder in preview mode")
        }
        .padding(.horizontal, 20)
        .padding(.vertical, 10)
        .background(.bar)
    }
}
