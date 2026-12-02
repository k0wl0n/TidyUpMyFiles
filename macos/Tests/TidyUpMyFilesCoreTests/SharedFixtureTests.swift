import XCTest
@testable import TidyUpMyFilesCore

/// The files in `shared/fixtures` are also read by the Windows tests: the rule files in `rules` (both apps keep
/// understanding the same `rules.yaml`) and the cases in `engine` (both apps pick the same rules and make the same
/// names for the same file).
final class SharedFixtureTests: XCTestCase {
    private let sharedFixtures = URL(fileURLWithPath: #filePath)
        .deletingLastPathComponent().deletingLastPathComponent().deletingLastPathComponent().deletingLastPathComponent()
        .appendingPathComponent("shared/fixtures")
    private var fixtures: URL { sharedFixtures.appendingPathComponent("rules") }
    private var engineFixtures: URL { sharedFixtures.appendingPathComponent("engine") }

    private func yamlFiles(in folder: URL) throws -> [URL] {
        try FileManager.default.contentsOfDirectory(at: folder, includingPropertiesForKeys: nil)
            .filter { $0.pathExtension == "yaml" }
            .sorted { $0.lastPathComponent < $1.lastPathComponent }
    }

    func testEveryFixtureDecodesAndRoundTrips() throws {
        let files = try yamlFiles(in: fixtures)
        XCTAssertGreaterThan(files.count, 15, "fixtures not found at \(fixtures.path)")
        for file in files {
            let decoded = try RulesYAML.decode(try String(contentsOf: file, encoding: .utf8))
            let written = try RulesYAML.encode(decoded)
            // Rules get a fresh id each time they are read, so compare what is written, not the values.
            XCTAssertEqual(try RulesYAML.encode(try RulesYAML.decode(written)), written, file.lastPathComponent)
        }
    }

    func testMacFileKeepsShortcutStepAndUnixPaths() throws {
        let text = try String(contentsOf: fixtures.appendingPathComponent("mac-paths-and-shortcut.yaml"), encoding: .utf8)
        let decoded = try RulesYAML.decode(try RulesYAML.encode(try RulesYAML.decode(text)))
        XCTAssertEqual(decoded.folders.first?.path, "/Users/x/Desktop")
        XCTAssertEqual(decoded.folders.first?.rules.first?.actions.first, .runShortcut(name: "Resize Images"))
    }

    func testInvalidFixturesFailWithTheExpectedMessage() throws {
        let list = try String(contentsOf: fixtures.appendingPathComponent("expected-errors.txt"), encoding: .utf8)
        let expectations = list.split(separator: "\n").map { $0.split(separator: "\t", maxSplits: 1).map(String.init) }
        XCTAssertGreaterThan(expectations.count, 5)
        for expectation in expectations {
            let name = expectation[0]
            let text = try String(contentsOf: fixtures.appendingPathComponent("invalid/\(name)"), encoding: .utf8)
            XCTAssertThrowsError(try RulesYAML.decode(text), name) { error in
                XCTAssertTrue(String(describing: error).contains(expectation[1]), "\(name): \(error)")
            }
        }
    }

    func testWindowsInstallersCountAsInstallers() {
        for name in ["setup.exe", "tool.msi", "tool.msix", "tool.appx", "app.appinstaller", "disk.dmg"] {
            XCTAssertEqual(FileKind.classify(fileName: name, isDirectory: false), .installer, name)
        }
    }

    // MARK: engine fixtures

    func testEveryEngineFixturePasses() throws {
        let files = try FileManager.default.contentsOfDirectory(at: engineFixtures, includingPropertiesForKeys: nil)
            .filter { $0.pathExtension == "json" }
            .sorted { $0.lastPathComponent < $1.lastPathComponent }
        XCTAssertGreaterThan(files.count, 20, "fixtures not found at \(engineFixtures.path)")
        for file in files {
            try checkEngineFixture(file)
        }
    }

    private func checkEngineFixture(_ file: URL) throws {
        let name = file.lastPathComponent
        let root = try XCTUnwrap(try JSONSerialization.jsonObject(with: Data(contentsOf: file)) as? [String: Any], name)
        let now = try XCTUnwrap(fixtureDate(root["now"] as? String), "\(name): now")
        let timeZone = try XCTUnwrap(TimeZone(identifier: try XCTUnwrap(root["timeZone"] as? String)), "\(name): timeZone")
        let facts = try fixtureFacts(try XCTUnwrap(root["facts"] as? [String: Any], name))
        let config = try RulesYAML.decode(try XCTUnwrap(root["rulesYaml"] as? String, name))

        let actual = RuleEngine(now: now, timeZone: timeZone).matches(config.folders.flatMap(\.rules), for: facts)

        // "rule: verb target, verb target": paths are written with ~ for the home folder.
        let actualLines = actual.map { match in
            let steps = match.steps.map { step in
                "\(step.action.verb) \(step.target.map { PathTools.abbreviate($0.path) } ?? "-")"
            }
            return "\(match.rule.name): " + steps.joined(separator: ", ")
        }
        let expectedLines = try XCTUnwrap(root["expected"] as? [[String: Any]], name).map { item in
            let steps = (item["steps"] as? [[String: Any]] ?? []).map { step in
                "\(step["verb"] as? String ?? "?") \(step["target"] as? String ?? "-")"
            }
            return "\(item["rule"] as? String ?? "?"): " + steps.joined(separator: ", ")
        }
        XCTAssertEqual(actualLines, expectedLines, name)
    }

    private func fixtureDate(_ text: String?) -> Date? {
        text.flatMap { ISO8601DateFormatter().date(from: $0) }
    }

    private func fixtureFacts(_ json: [String: Any]) throws -> FileFacts {
        func path(_ key: String) -> URL? {
            (json[key] as? String).map { URL(fileURLWithPath: PathTools.expandTilde($0)) }
        }
        return FileFacts(
            url: try XCTUnwrap(path("path")),
            isDirectory: json["isDirectory"] as? Bool ?? false,
            size: (json["size"] as? NSNumber)?.int64Value ?? 0,
            created: fixtureDate(json["created"] as? String),
            modified: fixtureDate(json["modified"] as? String),
            added: fixtureDate(json["added"] as? String),
            tags: json["tags"] as? [String] ?? [],
            colorLabel: (json["colorLabel"] as? String).flatMap { ColorLabel(name: $0) } ?? ColorLabel.none,
            sourceURLs: json["sourceURLs"] as? [String] ?? [],
            taken: fixtureDate(json["taken"] as? String),
            lastOpened: fixtureDate(json["lastOpened"] as? String),
            isEmpty: json["isEmpty"] as? Bool ?? false,
            textContent: json["textContent"] as? String,
            duplicateOf: path("duplicateOf"))
    }
}
