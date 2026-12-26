using System;
using System.Collections.Generic;
using System.Linq;
using System.Text.RegularExpressions;

namespace VoxClick.Windows;

public enum ShellCategory
{
    ReadOnly,
    SystemInfo,
    Process,
    FileWrite,
    FileDelete,
    Network,
    Registry,
    Service,
    Security,
    Account,
    Execution,
    Encoded,
    Download,
    Other,
}

/// <summary>Structured shell/CLI policy decision for approval UI and tests.</summary>
public sealed record ShellClassification(
    ShellCategory Category,
    ActionRisk Risk,
    IReadOnlyList<string> Reasons,
    string Summary);

/// <summary>
/// Classifies PowerShell/CLI command text into a policy category and risk.
/// The risk contract stays compatible with ActionPolicy.ShellRisk: benign
/// commands are Changing (confirmed in "every" mode) and destructive or
/// obfuscated/high-risk commands are Risky (always confirmed).
/// </summary>
public static class ShellPolicy
{
    private static readonly (ShellCategory Category, string Reason, Regex Pattern)[] Rules =
    {
        (ShellCategory.Encoded, "encoded or dynamically evaluated code", new Regex(
            @"(?i)((?<!\w)-(?:e|ec|enc|encodedcommand)(?!\w)|frombase64string|invoke-expression|\biex\b|scriptblock|invoke-command)",
            RegexOptions.Compiled)),
        (ShellCategory.Download, "fetches or downloads network content", new Regex(
            @"(?i)(downloadstring|downloadfile|invoke-webrequest|invoke-restmethod|start-bitstransfer|\bcurl\b|\bwget\b|certutil|bitsadmin|mshta|wscript|cscript|https?://)",
            RegexOptions.Compiled)),
        (ShellCategory.FileDelete, "deletes or clears files or machine data", new Regex(
            @"(?i)(\b(remove-item|remove-itemproperty|clear-item|clear-content|remove-appxpackage|uninstall-package|format-volume|clear-disk|remove-partition|remove-psdrive)\b|(?<![\w-])(rm|ri|rd|rmdir|del|erase|format)(?![\w-])|remove-item\s+-recurse|remove-item\s+[^\r\n]*\*)",
            RegexOptions.Compiled)),
        (ShellCategory.Process, "stops or restarts processes or computers", new Regex(
            @"(?i)(\b(stop-process|spps|taskkill|stop-computer|restart-computer|shutdown)\b)",
            RegexOptions.Compiled)),
        (ShellCategory.Registry, "changes Windows registry or boot settings", new Regex(
            @"(?i)(\b(reg\s+(?:add|delete|import|load|restore)|set-itemproperty|new-itemproperty|remove-itemproperty|bcdedit|diskpart|takeown)\b)",
            RegexOptions.Compiled)),
        (ShellCategory.Service, "creates or changes Windows services or scheduled tasks", new Regex(
            @"(?i)(\b(schtasks|sc\s+(?:create|config|delete|stop|start)|new-service|set-service|stop-service|services)\b)",
            RegexOptions.Compiled)),
        (ShellCategory.Account, "changes user accounts or permissions", new Regex(
            @"(?i)(\b(net\s+(?:user|localgroup)|add-localgroupmember|icacls|\battrib\b)\b)",
            RegexOptions.Compiled)),
        (ShellCategory.Security, "changes security or logging settings", new Regex(
            @"(?i)(\b(set-mppreference|clear-eventlog|wevtutil|vssadmin|wbadmin|cipher|set-executionpolicy|disable-[a-z]+|enable-[a-z]+)\b)",
            RegexOptions.Compiled)),
        (ShellCategory.Execution, "launches external or elevated programs", new Regex(
            @"(?i)(start-process[^\r\n]*(?:-verb\s+runas|https?://)|\|\s*(?:iex|invoke-expression|powershell|cmd))",
            RegexOptions.Compiled)),
        (ShellCategory.FileWrite, "writes or redirects files", new Regex(
            @"(?i)(\b(set-content|add-content|out-file|new-item|copy-item|move-item|rename-item)\b|>\s*[A-Za-z]:\\)",
            RegexOptions.Compiled)),
        (ShellCategory.Network, "uses network or remote administration tools", new Regex(
            @"(?i)(\b(test-netconnection|resolve-dnsname|ssh|scp|ftp|telnet)\b)",
            RegexOptions.Compiled)),
    };

    private static readonly Regex InfoCommand = new(
        @"(?i)^\s*(get-date|get-location|pwd|whoami|hostname|get-process|get-childitem|dir|ls|get-content|cat|echo|write-output)\b",
        RegexOptions.Compiled);

    public static ShellClassification Classify(string? command)
    {
        var text = (command ?? string.Empty).Trim();
        var reasons = new List<string>();
        var categories = new List<ShellCategory>();
        foreach (var rule in Rules)
        {
            if (!rule.Pattern.IsMatch(text)) continue;
            categories.Add(rule.Category);
            reasons.Add(rule.Reason);
        }

        var risky = DynamicAgent.IsDestructive(text) || DynamicAgent.IsHighRiskShell(text);
        var primary = categories.Count > 0
            ? categories[0]
            : InfoCommand.IsMatch(text)
                ? ShellCategory.ReadOnly
                : ShellCategory.Other;
        if (InfoCommand.IsMatch(text) && primary == ShellCategory.Other)
        {
            reasons.Add("reads system information");
        }
        if (risky && reasons.Count == 0)
        {
            reasons.Add("matched a destructive or high-risk shell pattern");
        }
        if (!risky && reasons.Count == 0)
        {
            reasons.Add("changes state through the shell");
        }

        var risk = risky ? ActionRisk.Risky : ActionRisk.Changing;
        var summary = $"{risk} shell ({primary}): {string.Join("; ", reasons.Take(2))}";
        if (summary.Length > 160) summary = summary[..160] + "…";
        return new ShellClassification(primary, risk, reasons, summary);
    }

    public static string DescribeForConfirmation(string? command)
    {
        var cmd = (command ?? string.Empty).Trim();
        var classification = Classify(cmd);
        return $"{classification.Summary}\n{cmd}";
    }
}
