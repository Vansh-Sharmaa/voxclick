import Foundation
import Testing
@testable import FreefallCore

/// Runtime discovery + fuzzy resolution for `open "name"` on macOS: no app
/// names live in the source, the index comes from the application folders.
@Suite struct AppIndexTests {
    let index = AppIndex(entries: [
        AppCandidate(name: "Visual Studio Code", path: "/Applications/Visual Studio Code.app",
                     aliases: ["Code", "com.microsoft.VSCode"]),
        AppCandidate(name: "Safari", path: "/Applications/Safari.app", aliases: ["Safari"]),
        AppCandidate(name: "Notepad", path: "/Applications/Notepad.app", aliases: []),
        AppCandidate(name: "Google Chrome", path: "/Applications/Google Chrome.app", aliases: ["Chrome"]),
        AppCandidate(name: "Calculator", path: "/System/Applications/Calculator.app", aliases: []),
        AppCandidate(name: "Windows Terminal", path: "/Applications/Windows Terminal.app", aliases: []),
    ])

    @Test func resolvesExactNamesAndAliases() {
        #expect(index.resolve("Safari")?.name == "Safari")
        #expect(index.resolve("safari")?.name == "Safari")
        #expect(index.resolve("code")?.name == "Visual Studio Code")
        #expect(index.resolve("Code")?.name == "Visual Studio Code")
        #expect(index.resolve("chrome")?.name == "Google Chrome")
        #expect(index.resolve("com.microsoft.vscode")?.name == "Visual Studio Code")
    }

    @Test func resolvesNaturalPhrasesWithoutAHardcodedTable() {
        #expect(index.resolve("code application")?.name == "Visual Studio Code")
        #expect(index.resolve("open the code app")?.name == "Visual Studio Code")
        #expect(index.resolve("vs code")?.name == "Visual Studio Code")
        #expect(index.resolve("calc")?.name == "Calculator")
        #expect(index.resolve("terminal")?.name == "Windows Terminal")
        #expect(index.resolve("notpad")?.name == "Notepad")
    }

    @Test func missesReturnNil() {
        #expect(index.resolve("") == nil)
        #expect(index.resolve("definitely-not-installed-xyz") == nil)
    }

    @Test func normalizesCamelCaseAndPunctuation() {
        #expect(AppIndex.normalize("VSCode") == "vs code")
        #expect(AppIndex.normalize("7-Zip File Manager") == "7 zip file manager")
        #expect(AppIndex.normalize("Notepad++") == "notepad plus plus")
        #expect(AppIndex.cleanQuery("open the Code app") == "code")
        #expect(AppIndex.cleanQuery("the \"Code.app\" application") == "code")
    }

    @Test func scansBundlesFromInjectedFolders() throws {
        let root = FileManager.default.temporaryDirectory
            .appendingPathComponent("freefall-app-index-\(UUID().uuidString)")
        let app = root.appendingPathComponent("Demo Suite.app/Contents")
        try FileManager.default.createDirectory(at: app, withIntermediateDirectories: true)
        defer { try? FileManager.default.removeItem(at: root) }
        let plist: [String: Any] = [
            "CFBundleDisplayName": "Demo Suite",
            "CFBundleName": "DemoSuite",
            "CFBundleExecutable": "DemoSuiteBin",
            "CFBundleIdentifier": "com.example.demo-suite",
        ]
        let data = try PropertyListSerialization.data(fromPropertyList: plist, format: .xml, options: 0)
        try data.write(to: app.appendingPathComponent("Info.plist"))

        let scanned = AppIndex.scan(home: root.path, directories: [root.path])
        #expect(scanned.entries.count == 1)
        #expect(scanned.resolve("demo suite")?.path.hasSuffix("Demo Suite.app") == true)
        #expect(scanned.resolve("demosuitebin")?.name == "Demo Suite")
        #expect(scanned.resolve("com.example.demo-suite")?.name == "Demo Suite")
    }
}
