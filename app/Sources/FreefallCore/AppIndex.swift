import Foundation

/// One installed app found on this Mac at runtime.
public struct AppCandidate: Equatable, Sendable {
    /// Name shown to the user (bundle display name, bundle name or file stem).
    public let name: String
    /// Absolute path of the `.app` bundle.
    public let path: String
    /// Other names the same app answers to (file stem, executable, bundle id).
    public let aliases: [String]

    public init(name: String, path: String, aliases: [String] = []) {
        self.name = name
        self.path = path
        self.aliases = aliases
    }
}

/// Runtime index of installed `.app` bundles. No app names are hardcoded:
/// the application folders are scanned and names come from each bundle
/// (Info.plist and file name). Matching is fuzzy and deterministic:
/// exact names/aliases, prefix, substring, token matches, initials
/// ("vs code" -> Visual Studio Code) and small typos ("notpad" -> Notepad).
public struct AppIndex: Equatable, Sendable {
    public let entries: [AppCandidate]

    public init(entries: [AppCandidate]) {
        self.entries = entries
    }

    /// Scan the standard application folders (`OpenTarget.appDirectories`)
    /// for `.app` bundles, including subfolders such as Utilities.
    public static func scan(home: String, directories: [String]? = nil, maxDepth: Int = 3) -> AppIndex {
        let fm = FileManager.default
        var seen = Set<String>()
        var entries: [AppCandidate] = []
        for dir in directories ?? OpenTarget.appDirectories(home: home) {
            scanFolder(dir, depth: 0, maxDepth: maxDepth, fm: fm, seen: &seen, into: &entries)
        }
        return AppIndex(entries: entries)
    }

    private static func scanFolder(_ dir: String, depth: Int, maxDepth: Int, fm: FileManager,
                                   seen: inout Set<String>, into entries: inout [AppCandidate]) {
        guard depth <= maxDepth, let names = try? fm.contentsOfDirectory(atPath: dir) else { return }
        for entry in names.sorted() {
            if entry.hasPrefix(".") { continue }
            let path = dir + "/" + entry
            if entry.lowercased().hasSuffix(".app") {
                if seen.insert(path).inserted,
                   let candidate = candidate(path: path, fallbackName: (entry as NSString).deletingPathExtension) {
                    entries.append(candidate)
                }
                continue  // never descend into a bundle
            }
            var isDir: ObjCBool = false
            if fm.fileExists(atPath: path, isDirectory: &isDir), isDir.boolValue {
                scanFolder(path, depth: depth + 1, maxDepth: maxDepth, fm: fm, seen: &seen, into: &entries)
            }
        }
    }

    private static func candidate(path: String, fallbackName: String) -> AppCandidate? {
        let plistPath = path + "/Contents/Info.plist"
        let info = (NSDictionary(contentsOfFile: plistPath) as? [String: Any]) ?? [:]
        func str(_ key: String) -> String? {
            guard let value = info[key] as? String else { return nil }
            let trimmed = value.trimmingCharacters(in: .whitespacesAndNewlines)
            return trimmed.isEmpty ? nil : trimmed
        }
        let name = str("CFBundleDisplayName") ?? str("CFBundleName") ?? fallbackName
        if name.isEmpty { return nil }
        var aliases: [String] = []
        func add(_ value: String?) {
            guard let value = value else { return }
            let trimmed = value.trimmingCharacters(in: .whitespacesAndNewlines)
            guard !trimmed.isEmpty, trimmed.caseInsensitiveCompare(name) != .orderedSame else { return }
            if !aliases.contains(where: { $0.caseInsensitiveCompare(trimmed) == .orderedSame }) {
                aliases.append(trimmed)
            }
        }
        add(fallbackName)
        add(str("CFBundleName"))
        add(str("CFBundleExecutable"))
        add(str("CFBundleIdentifier"))
        return AppCandidate(name: name, path: path, aliases: aliases)
    }

    /// The best app for what the user said, or nil.
    public func resolve(_ query: String) -> AppCandidate? {
        let q = AppIndex.cleanQuery(query)
        guard !q.isEmpty else { return nil }
        let tokens = q.split(separator: " ").map(String.init)
        let compact = tokens.joined()
        var best: (entry: AppCandidate, score: Int)?
        for entry in entries {
            guard let score = AppIndex.score(entry: entry, query: q, tokens: tokens, compact: compact) else {
                continue
            }
            if let current = best {
                if score > current.score || (score == current.score && AppIndex.tieBreak(entry, current.entry)) {
                    best = (entry, score)
                }
            } else {
                best = (entry, score)
            }
        }
        return best?.entry
    }

    // MARK: - Normalization and scoring

    /// Lowercase words with separators normalized to single spaces.
    public static func normalize(_ text: String) -> String {
        let chars = Array(text)
        var out = ""
        var prevSpace = true
        var prevLower = false
        for (i, ch) in chars.enumerated() {
            if ch == "+" {
                if !prevSpace && !out.isEmpty { out.append(" ") }
                out += "plus "
                prevSpace = true
                prevLower = false
                continue
            }
            if ch.isLetter || ch.isNumber {
                let nextLower = i + 1 < chars.count && chars[i + 1].isLowercase
                let prevUpper = i > 0 && chars[i - 1].isUppercase
                let boundary = !prevSpace && ch.isUppercase && (prevLower || (prevUpper && nextLower))
                if boundary { out.append(" ") }
                out += String(ch).lowercased()
                prevSpace = false
                prevLower = ch.isLowercase || ch.isNumber
            } else {
                if !prevSpace && !out.isEmpty { out.append(" ") }
                prevSpace = true
                prevLower = false
            }
        }
        return out.split(separator: " ").joined(separator: " ")
    }

    /// Normalize a request into the name to match: quotes, a trailing
    /// "app"/"application"/"folder", and a bundle extension are removed.
    public static func cleanQuery(_ query: String) -> String {
        var text = query.trimmingCharacters(in: .whitespacesAndNewlines)
        let suffixes = [" application", " app", " program", " shortcut", " folder"]
        var changed = true
        while changed {
            changed = false
            let lower = text.lowercased()
            for suffix in suffixes where lower.hasSuffix(suffix) {
                text = String(text.dropLast(suffix.count)).trimmingCharacters(in: .whitespacesAndNewlines)
                changed = true
                break
            }
        }
        text = String(text.filter { !"\"'“”‘’".contains($0) })
        let lower = text.lowercased()
        for ext in [".app", ".exe", ".lnk", ".desktop", ".url"] where lower.hasSuffix(ext) {
            text = String(text.dropLast(ext.count))
            break
        }
        var normalized = normalize(text)
        for prefix in ["open ", "launch ", "start "] where normalized.hasPrefix(prefix) {
            normalized = String(normalized.dropFirst(prefix.count)).trimmingCharacters(in: .whitespaces)
            break
        }
        for prefix in ["the ", "my "] where normalized.hasPrefix(prefix) {
            normalized = String(normalized.dropFirst(prefix.count)).trimmingCharacters(in: .whitespaces)
        }
        return normalized
    }

    private static func score(entry: AppCandidate, query: String, tokens: [String], compact: String) -> Int? {
        var best = 0
        for raw in [entry.name] + entry.aliases {
            let name = normalize(raw)
            if name.isEmpty { continue }
            let nameCompact = name.split(separator: " ").joined()
            var score = 0
            if name == query || (!compact.isEmpty && nameCompact == compact) {
                score = 1000
            } else if name.hasPrefix(query) || (!compact.isEmpty && nameCompact.hasPrefix(compact)) {
                let extra = max(0, name.count - query.count)
                score = 820 - min(extra, 160) / 4
            } else if name.contains(query) || (!compact.isEmpty && nameCompact.contains(compact)) {
                let extra = max(0, name.count - query.count)
                score = 720 - min(extra, 200) / 4
            }
            let nameTokens = name.split(separator: " ").map(String.init)
            if let tokenScore = tokenScore(queryTokens: tokens, nameTokens: nameTokens) {
                score = max(score, tokenScore)
            }
            if score < 600 && query.count >= 3, let fuzzy = fuzzyScore(query: query, name: name) {
                score = max(score, fuzzy)
            }
            best = max(best, score)
        }
        let floor = query.count < 3 ? 650 : 380
        return best >= floor ? best : nil
    }

    /// Every query word must match a name word (exact, prefix or close typo)
    /// or the initials of a consecutive group of name words. Fewer unmatched
    /// name words score higher.
    private static func tokenScore(queryTokens: [String], nameTokens: [String]) -> Int? {
        if queryTokens.isEmpty || nameTokens.isEmpty { return nil }
        var covered = Array(repeating: false, count: nameTokens.count)
        for query in queryTokens {
            var best: (start: Int, end: Int, score: Int)?
            for (i, name) in nameTokens.enumerated() {
                if let score = tokenMatchScore(query: query, name: name) {
                    if best == nil || score > best!.score { best = (i, i, score) }
                }
            }
            if query.allSatisfy({ $0.isLetter }), query.count >= 2 {
                for start in 0..<nameTokens.count {
                    var initials = ""
                    for end in start..<min(nameTokens.count, start + 4) {
                        if let first = nameTokens[end].first { initials.append(first) }
                        if end > start && initials == query {
                            let score = 92
                            if best == nil || score > best!.score { best = (start, end, score) }
                        }
                    }
                }
            }
            guard let hit = best else { return nil }
            for i in hit.start...hit.end { covered[i] = true }
        }
        let matched = covered.filter { $0 }.count
        let extra = max(0, nameTokens.count - matched)
        return 650 - extra * 18
    }

    private static func tokenMatchScore(query: String, name: String) -> Int? {
        if query == name { return 100 }
        if query.count >= 2 && name.hasPrefix(query) { return 88 }
        if query.count >= 4 && name.count >= 4 {
            let sim = similarity(query, name)
            if sim >= 0.78 { return 55 + Int((sim * 30.0).rounded()) }
        }
        return nil
    }

    private static func fuzzyScore(query: String, name: String) -> Int? {
        let compactName = name.split(separator: " ").joined()
        let compactQuery = query.split(separator: " ").joined()
        if compactQuery.count < 3 || compactName.count < 3 { return nil }
        var best = 0.0
        let sim = similarity(compactQuery, compactName)
        if sim >= 0.72 { best = max(best, sim) }
        if query.split(separator: " ").count == 1 {
            for word in name.split(separator: " ").map(String.init) where word.count >= 3 {
                let wordSim = similarity(query, word)
                if wordSim >= 0.74 { best = max(best, wordSim) }
            }
        }
        return best > 0 ? 300 + Int((best * 220.0).rounded()) : nil
    }

    /// 0...1 similarity based on Levenshtein distance.
    private static func similarity(_ a: String, _ b: String) -> Double {
        let left = Array(a)
        let right = Array(b)
        let longest = max(left.count, right.count)
        if longest == 0 { return 1.0 }
        return 1.0 - Double(levenshtein(left, right)) / Double(longest)
    }

    private static func levenshtein(_ a: [Character], _ b: [Character]) -> Int {
        if a.isEmpty { return b.count }
        if b.isEmpty { return a.count }
        var previous = Array(0...b.count)
        var current = Array(repeating: 0, count: b.count + 1)
        for i in 1...a.count {
            current[0] = i
            for j in 1...b.count {
                let cost = a[i - 1] == b[j - 1] ? 0 : 1
                current[j] = min(previous[j] + 1, current[j - 1] + 1, previous[j - 1] + cost)
            }
            swap(&previous, &current)
        }
        return previous[b.count]
    }

    private static func tieBreak(_ a: AppCandidate, _ b: AppCandidate) -> Bool {
        let aName = normalize(a.name)
        let bName = normalize(b.name)
        let aWords = aName.split(separator: " ").count
        let bWords = bName.split(separator: " ").count
        if aWords != bWords { return aWords < bWords }
        if aName.count != bName.count { return aName.count < bName.count }
        return a.name < b.name
    }
}
