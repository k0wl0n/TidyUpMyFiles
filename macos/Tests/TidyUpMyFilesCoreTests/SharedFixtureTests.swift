import XCTest
@testable import TidyUpMyFilesCore

/// The rule files in `shared/fixtures/rules` are also read by the Windows tests, so both apps keep
/// understanding the same `rules.yaml`.
final class SharedFixtureTests: XCTestCase {
    private let fixtures = URL(fileURLWithPath: #filePath)
        .deletingLastPathComponent().deletingLastPathComponent().deletingLastPathComponent().deletingLastPathComponent()
        .appendingPathComponent("shared/fixtures/rules")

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
}
