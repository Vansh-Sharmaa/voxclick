import type { ReactNode } from "react";
import { CodeBlock } from "@/components/ui/code-block";

type MarkdownProps = {
  text: string;
  className?: string;
  streaming?: boolean;
};

const INLINE_RE = /(\*\*[^*\n]+\*\*|`[^`\n]+`|\[[^\]\n]+\]\((?:https?:\/\/)[^\s)]+\)|\*[^*\n]+\*)/g;

function renderInline(text: string, keyPrefix: string): ReactNode[] {
  const nodes: ReactNode[] = [];
  let lastIndex = 0;
  let match: RegExpExecArray | null;
  let index = 0;
  INLINE_RE.lastIndex = 0;
  while ((match = INLINE_RE.exec(text)) !== null) {
    if (match.index > lastIndex) {
      nodes.push(text.slice(lastIndex, match.index));
    }
    const token = match[0];
    const key = `${keyPrefix}-${index++}`;
    if (token.startsWith("**") && token.endsWith("**")) {
      nodes.push(
        <strong key={key} className="font-semibold text-[var(--text-primary)]">
          {token.slice(2, -2)}
        </strong>
      );
    } else if (token.startsWith("`") && token.endsWith("`")) {
      nodes.push(
        <code
          key={key}
          className="rounded bg-white/10 px-1 py-0.5 font-mono text-[11.5px] text-blue-200"
        >
          {token.slice(1, -1)}
        </code>
      );
    } else if (token.startsWith("[")) {
      const split = token.indexOf("](");
      const label = token.slice(1, split);
      const href = token.slice(split + 2, -1);
      nodes.push(
        <a
          key={key}
          href={href}
          target="_blank"
          rel="noreferrer noopener"
          className="text-blue-400 underline decoration-blue-400/40 underline-offset-2 hover:text-blue-300"
        >
          {label}
        </a>
      );
    } else if (token.startsWith("*") && token.endsWith("*")) {
      nodes.push(
        <em key={key} className="italic">
          {token.slice(1, -1)}
        </em>
      );
    } else {
      nodes.push(token);
    }
    lastIndex = match.index + token.length;
  }
  if (lastIndex < text.length) {
    nodes.push(text.slice(lastIndex));
  }
  return nodes.length ? nodes : [text];
}

function splitTableRow(line: string): string[] {
  const trimmed = line.trim().replace(/^\|/, "").replace(/\|$/, "");
  return trimmed.split("|").map((cell) => cell.trim());
}

function isTableSeparator(line: string): boolean {
  return /^\s*\|?\s*:?-{2,}:?\s*(\|\s*:?-{2,}:?\s*)+\|?\s*$/.test(line);
}

export function Markdown({ text, className = "", streaming = false }: MarkdownProps) {
  const lines = (text || "").replace(/\r\n/g, "\n").split("\n");
  const blocks: ReactNode[] = [];
  let i = 0;
  let blockKey = 0;

  while (i < lines.length) {
    const line = lines[i];

    if (!line.trim()) {
      i += 1;
      continue;
    }

    const fence = line.match(/^\s*```([\w+-]*)\s*$/);
    if (fence) {
      const language = fence[1] || "";
      const codeLines: string[] = [];
      i += 1;
      while (i < lines.length && !/^\s*```\s*$/.test(lines[i])) {
        codeLines.push(lines[i]);
        i += 1;
      }
      if (i < lines.length) i += 1;
      blocks.push(
        <CodeBlock
          key={`code-${blockKey++}`}
          code={codeLines.join("\n")}
          language={language}
          showLineNumbers={codeLines.length > 4}
        />
      );
      continue;
    }

    const heading = line.match(/^\s*(#{1,4})\s+(.*)$/);
    if (heading) {
      const level = heading[1].length;
      const content = renderInline(heading[2], `h-${blockKey}`);
      const cls =
        level === 1
          ? "mt-1 mb-2 text-lg font-semibold"
          : level === 2
            ? "mt-3 mb-1.5 text-base font-semibold"
            : "mt-2 mb-1 text-sm font-semibold";
      blocks.push(
        <div key={`h-${blockKey++}`} className={`${cls} text-[var(--text-primary)]`}>
          {content}
        </div>
      );
      i += 1;
      continue;
    }

    if (/^\s*([-*_])\1{2,}\s*$/.test(line)) {
      blocks.push(<hr key={`hr-${blockKey++}`} className="my-3 border-[var(--border-subtle)]" />);
      i += 1;
      continue;
    }

    if (line.trimStart().startsWith("|") && i + 1 < lines.length && isTableSeparator(lines[i + 1])) {
      const header = splitTableRow(line);
      i += 2;
      const rows: string[][] = [];
      while (i < lines.length && lines[i].trim().startsWith("|")) {
        rows.push(splitTableRow(lines[i]));
        i += 1;
      }
      blocks.push(
        <div
          key={`table-${blockKey++}`}
          className="my-2 overflow-x-auto rounded-xl border border-[var(--border-subtle)]"
        >
          <table className="w-full border-collapse text-xs">
            <thead className="bg-white/[0.04]">
              <tr>
                {header.map((cell, ci) => (
                  <th
                    key={ci}
                    className="border-b border-[var(--border-subtle)] px-3 py-2 text-left font-semibold text-[var(--text-primary)]"
                  >
                    {renderInline(cell, `th-${ci}`)}
                  </th>
                ))}
              </tr>
            </thead>
            <tbody>
              {rows.map((row, ri) => (
                <tr key={ri} className="border-b border-[var(--border-subtle)] last:border-b-0">
                  {header.map((_, ci) => (
                    <td key={ci} className="px-3 py-2 align-top text-[var(--text-secondary)]">
                      {renderInline(row[ci] || "", `td-${ri}-${ci}`)}
                    </td>
                  ))}
                </tr>
              ))}
            </tbody>
          </table>
        </div>
      );
      continue;
    }

    if (line.trimStart().startsWith(">")) {
      const quote: string[] = [];
      while (i < lines.length && lines[i].trimStart().startsWith(">")) {
        quote.push(lines[i].trimStart().replace(/^>\s?/, ""));
        i += 1;
      }
      blocks.push(
        <blockquote
          key={`quote-${blockKey++}`}
          className="my-2 border-l-2 border-blue-500/50 pl-3 text-[var(--text-secondary)]"
        >
          {renderInline(quote.join(" "), `q-${blockKey}`)}
        </blockquote>
      );
      continue;
    }

    if (/^\s*[-*+]\s+/.test(line)) {
      const items: string[] = [];
      while (i < lines.length && /^\s*[-*+]\s+/.test(lines[i])) {
        items.push(lines[i].replace(/^\s*[-*+]\s+/, ""));
        i += 1;
      }
      blocks.push(
        <ul key={`ul-${blockKey++}`} className="my-1.5 list-disc space-y-1 pl-5">
          {items.map((item, ii) => (
            <li key={ii}>{renderInline(item, `li-${blockKey}-${ii}`)}</li>
          ))}
        </ul>
      );
      continue;
    }

    if (/^\s*\d+[.)]\s+/.test(line)) {
      const items: string[] = [];
      while (i < lines.length && /^\s*\d+[.)]\s+/.test(lines[i])) {
        items.push(lines[i].replace(/^\s*\d+[.)]\s+/, ""));
        i += 1;
      }
      blocks.push(
        <ol key={`ol-${blockKey++}`} className="my-1.5 list-decimal space-y-1 pl-5">
          {items.map((item, ii) => (
            <li key={ii}>{renderInline(item, `oli-${blockKey}-${ii}`)}</li>
          ))}
        </ol>
      );
      continue;
    }

    const paragraph: string[] = [];
    while (
      i < lines.length &&
      lines[i].trim() &&
      !/^\s*(```|#{1,4}\s|>\s|[-*+]\s|\d+[.)]\s)/.test(lines[i]) &&
      !(lines[i].trimStart().startsWith("|") && i + 1 < lines.length && isTableSeparator(lines[i + 1]))
    ) {
      paragraph.push(lines[i]);
      i += 1;
    }
    if (paragraph.length === 0) {
      paragraph.push(lines[i]);
      i += 1;
    }
    blocks.push(
      <p key={`p-${blockKey++}`} className="my-1.5 whitespace-pre-wrap">
        {renderInline(paragraph.join("\n"), `p-${blockKey}`)}
      </p>
    );
  }

  return (
    <div className={`text-sm leading-relaxed text-[var(--text-primary)] ${className}`}>
      {blocks.length > 0 ? (
        blocks
      ) : streaming ? (
        <span className="inline-flex items-center gap-1 text-[var(--text-muted)]">
          <span className="h-1.5 w-1.5 animate-pulse rounded-full bg-blue-400" />
          <span className="text-xs">Thinking…</span>
        </span>
      ) : (
        <span className="text-[var(--text-muted)]">(empty)</span>
      )}
      {streaming && blocks.length > 0 && (
        <span className="ml-0.5 inline-block h-3.5 w-1.5 animate-pulse rounded-sm bg-blue-400 align-middle" />
      )}
    </div>
  );
}
