import { useState } from "react";
import { RiCheckLine, RiFileCopyLine } from "@remixicon/react";

type CodeBlockProps = {
  code: string;
  language?: string;
  showLineNumbers?: boolean;
  className?: string;
};

export function CodeBlock({ code, language, showLineNumbers = false, className = "" }: CodeBlockProps) {
  const [copied, setCopied] = useState(false);
  const lines = code.replace(/\n$/, "").split("\n");

  const copy = async () => {
    try {
      await navigator.clipboard.writeText(code);
    } catch {
      const area = document.createElement("textarea");
      area.value = code;
      area.style.position = "fixed";
      area.style.opacity = "0";
      document.body.appendChild(area);
      area.select();
      try {
        document.execCommand("copy");
      } catch {
        // Clipboard is unavailable in this host.
      }
      document.body.removeChild(area);
    }
    setCopied(true);
    window.setTimeout(() => setCopied(false), 1600);
  };

  return (
    <div className={`group my-2 overflow-hidden rounded-xl border border-[var(--border-subtle)] bg-[#0b0b0f] ${className}`}>
      <div className="flex items-center justify-between border-b border-white/5 bg-white/[0.03] px-3 py-1.5">
        <span className="font-mono text-[10px] uppercase tracking-wider text-[var(--text-muted)]">
          {language || "text"}
        </span>
        <button
          type="button"
          onClick={copy}
          className="inline-flex items-center gap-1 rounded-md px-1.5 py-0.5 text-[10px] text-[var(--text-secondary)] transition-colors hover:bg-white/10 hover:text-[var(--text-primary)]"
        >
          {copied ? <RiCheckLine size={12} className="text-emerald-400" /> : <RiFileCopyLine size={12} />}
          <span>{copied ? "Copied" : "Copy"}</span>
        </button>
      </div>
      <div className="overflow-x-auto px-3 py-2.5">
        <pre className="font-mono text-[11.5px] leading-relaxed text-zinc-200">
          {showLineNumbers ? (
            <code>
              {lines.map((line, index) => (
                <div key={index} className="flex">
                  <span className="mr-3 inline-block w-7 shrink-0 select-none text-right text-zinc-600">
                    {index + 1}
                  </span>
                  <span className="whitespace-pre">{line || " "}</span>
                </div>
              ))}
            </code>
          ) : (
            <code className="whitespace-pre">{code}</code>
          )}
        </pre>
      </div>
    </div>
  );
}
