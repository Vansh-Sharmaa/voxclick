import { useMemo, useState } from "react";
import {
  RiArrowGoBackLine,
  RiCloseLine,
  RiExternalLinkLine,
  RiFileSearchLine,
  RiFolderOpenLine,
  RiPauseLine,
  RiPlayLine,
  RiPrinterLine,
  RiRefreshLine,
  RiStopCircleLine,
} from "@remixicon/react";
import { Markdown } from "@/components/ui/markdown";
import { CodeBlock } from "@/components/ui/code-block";
import { ArtifactChip } from "@/components/affectui/artifact-chip-clean";
import type { JobDetailPayload, LessonState, ViewerPayload } from "./types";

type ViewerTab = "document" | "job" | "lesson";

type ViewerPaneProps = {
  activeTab: ViewerTab;
  onTabChange: (tab: ViewerTab) => void;
  viewer: ViewerPayload | null;
  jobDetail: (JobDetailPayload & { loading?: boolean; error?: string }) | null;
  lesson: LessonState | null;
  onOpenArtifact: (path: string, title?: string) => void;
  onOpenExternal: (path: string) => void;
  onReveal: (path: string) => void;
  onPrint: (path: string) => void;
  onJobAction: (action: "resume" | "stop" | "pause", id?: string) => void;
  onLessonControl: (control: string) => void;
  onClosePane: () => void;
};

export function ViewerPane({
  activeTab,
  onTabChange,
  viewer,
  jobDetail,
  lesson,
  onOpenArtifact,
  onOpenExternal,
  onReveal,
  onPrint,
  onJobAction,
  onLessonControl,
  onClosePane,
}: ViewerPaneProps) {
  const tabs: { key: ViewerTab; label: string; badge?: string }[] = [
    { key: "document", label: "Document", badge: viewer?.title ? "1" : undefined },
    { key: "job", label: "Job", badge: jobDetail ? "1" : undefined },
    { key: "lesson", label: "Lesson", badge: lesson?.active ? "live" : undefined },
  ];
  return (
    <aside className="flex h-full min-h-0 min-w-0 flex-col border-l border-[var(--border-subtle)] bg-[var(--bg-primary)]">
      <div className="flex shrink-0 items-center gap-1 border-b border-[var(--border-subtle)] px-2 py-2">
        <div className="flex flex-1 items-center gap-1">
          {tabs.map((tab) => {
            const active = activeTab === tab.key;
            return (
              <button
                key={tab.key}
                type="button"
                onClick={() => onTabChange(tab.key)}
                className={`inline-flex items-center gap-1.5 rounded-lg px-2.5 py-1.5 text-xs font-medium transition-colors ${
                  active
                    ? "bg-[var(--bg-hover)] text-[var(--text-primary)]"
                    : "text-[var(--text-secondary)] hover:bg-[var(--bg-secondary)] hover:text-[var(--text-primary)]"
                }`}
              >
                <span>{tab.label}</span>
                {tab.badge && (
                  <span className="rounded-full bg-white/10 px-1.5 text-[9px] font-semibold text-[var(--text-secondary)]">
                    {tab.badge}
                  </span>
                )}
              </button>
            );
          })}
        </div>
        <button
          type="button"
          onClick={onClosePane}
          title="Close viewer pane"
          className="rounded-lg p-1.5 text-[var(--text-muted)] hover:bg-[var(--bg-hover)] hover:text-[var(--text-primary)]"
        >
          <RiCloseLine size={15} />
        </button>
      </div>
      <div className="min-h-0 flex-1 overflow-y-auto">
        {activeTab === "document" && (
          <DocumentViewer viewer={viewer} onOpenArtifact={onOpenArtifact} onOpenExternal={onOpenExternal} onReveal={onReveal} onPrint={onPrint} />
        )}
        {activeTab === "job" && (
          <JobDetailView detail={jobDetail} onJobAction={onJobAction} onOpenArtifact={onOpenArtifact} />
        )}
        {activeTab === "lesson" && <LessonStageView lesson={lesson} onControl={onLessonControl} />}
      </div>
    </aside>
  );
}

function DocumentViewer({
  viewer,
  onOpenExternal,
  onReveal,
  onPrint,
}: {
  viewer: ViewerPayload | null;
  onOpenArtifact: (path: string, title?: string) => void;
  onOpenExternal: (path: string) => void;
  onReveal: (path: string) => void;
  onPrint: (path: string) => void;
}) {
  if (!viewer) {
    return (
      <div className="flex h-full min-h-[260px] flex-col items-center justify-center gap-2 p-8 text-center">
        <RiFileSearchLine size={22} className="text-[var(--text-muted)]" />
        <div className="text-sm font-medium text-[var(--text-primary)]">No document open</div>
        <div className="max-w-xs text-xs text-[var(--text-secondary)]">
          Open an artifact card or file from Artifacts to preview XLSX, CSV, PDF, DOCX, Markdown, HTML, images, JSON or diffs.
        </div>
      </div>
    );
  }
  const path = viewer.path || "";
  return (
    <div className="flex min-h-0 flex-col">
      <div className="sticky top-0 z-10 border-b border-[var(--border-subtle)] bg-[var(--bg-primary)]/95 px-3 py-2.5 backdrop-blur">
        <div className="flex items-center justify-between gap-2">
          <div className="min-w-0">
            <div className="truncate text-xs font-semibold text-[var(--text-primary)]" title={viewer.title || path}>
              {viewer.title || path.split(/[\\/]/).pop() || "Document"}
            </div>
            <div className="truncate font-mono text-[10px] text-[var(--text-muted)]" title={path}>
              {path}
            </div>
          </div>
          <div className="flex shrink-0 items-center gap-1">
            {path && (
              <>
                <button
                  type="button"
                  title="Reveal in Explorer"
                  onClick={() => onReveal(path)}
                  className="rounded-lg border border-[var(--border-subtle)] p-1.5 text-[var(--text-secondary)] hover:bg-[var(--bg-hover)] hover:text-[var(--text-primary)]"
                >
                  <RiFolderOpenLine size={14} />
                </button>
                <button
                  type="button"
                  title="Open externally"
                  onClick={() => onOpenExternal(path)}
                  className="rounded-lg border border-[var(--border-subtle)] p-1.5 text-[var(--text-secondary)] hover:bg-[var(--bg-hover)] hover:text-[var(--text-primary)]"
                >
                  <RiExternalLinkLine size={14} />
                </button>
              </>
            )}
          </div>
        </div>
      </div>
      <div className="p-3">
        <DocumentBody viewer={viewer} onPrint={onPrint} />
      </div>
    </div>
  );
}

function DocumentBody({ viewer, onPrint }: { viewer: ViewerPayload; onPrint: (path: string) => void }) {
  const kind = viewer.kind || "text";
  const payload = viewer.payload as Record<string, unknown> | undefined;

  if (kind === "loading") {
    return (
      <div className="flex h-48 items-center justify-center gap-2 rounded-xl border border-[var(--border-subtle)] bg-[var(--bg-secondary)] text-xs text-[var(--text-secondary)]">
        <RiRefreshLine size={14} className="animate-spin" />
        <span>Loading preview…</span>
      </div>
    );
  }

  if (kind === "error" || kind === "unsupported") {
    return (
      <div className="rounded-xl border border-[var(--border-subtle)] bg-[var(--bg-secondary)] p-4 text-xs text-[var(--text-secondary)]">
        <div className="font-medium text-[var(--text-primary)]">{kind === "error" ? "Unable to preview" : "Preview unavailable"}</div>
        <div className="mt-1">{viewer.error || "Open externally to inspect this file."}</div>
      </div>
    );
  }

  if (kind === "image" && viewer.dataUrl) {
    return (
      <div className="overflow-hidden rounded-xl border border-[var(--border-subtle)] bg-[var(--bg-secondary)] p-2">
        <img src={viewer.dataUrl} alt={viewer.title || "Artifact preview"} className="mx-auto max-h-[70vh] max-w-full rounded-lg object-contain" />
      </div>
    );
  }

  if (kind === "structured" && payload) {
    const docKind = String(payload.kind || "");
    if (docKind === "spreadsheet") return <SpreadsheetView payload={payload} />;
    if (docKind === "pdf") return <PdfViewer payload={payload} viewer={viewer} onPrint={onPrint} />;
    return <StructuredDocument payload={payload} />;
  }

  if (kind === "markdown") {
    return (
      <div className="rounded-xl border border-[var(--border-subtle)] bg-[var(--bg-secondary)] p-4">
        <Markdown text={viewer.text || ""} />
      </div>
    );
  }

  if (kind === "html") {
    return (
      <div className="overflow-hidden rounded-xl border border-[var(--border-subtle)] bg-white">
        <iframe
          title={viewer.title || "HTML preview"}
          srcDoc={viewer.text || ""}
          sandbox=""
          className="h-[68vh] w-full border-0 bg-white"
        />
      </div>
    );
  }

  if (kind === "json") {
    let pretty = viewer.text || "";
    try {
      pretty = JSON.stringify(JSON.parse(pretty), null, 2);
    } catch {
      // Keep the raw text when it is not valid JSON.
    }
    return <CodeBlock code={pretty} language="json" showLineNumbers className="my-0" />;
  }

  if (kind === "diff") {
    return <DiffView text={viewer.text || ""} />;
  }

  return <CodeBlock code={viewer.text || ""} language={viewer.language || "text"} showLineNumbers className="my-0" />;
}

type SheetCell = {
  v?: unknown;
  s?: {
    b?: boolean;
    i?: boolean;
    u?: boolean;
    fg?: string;
    bg?: string;
    al?: string;
    va?: string;
    wrap?: boolean;
    nf?: string;
  };
};

type SheetData = {
  name?: string;
  rows?: unknown[][];
  cells?: SheetCell[][];
  column_widths?: number[];
  frozen?: { rows?: number; cols?: number };
  delimiter?: string;
};

function cellText(cell: SheetCell | unknown): string {
  if (cell == null) return "";
  if (typeof cell === "object" && "v" in (cell as Record<string, unknown>)) {
    const v = (cell as SheetCell).v;
    return v == null ? "" : String(v);
  }
  return String(cell);
}

function SpreadsheetView({ payload }: { payload: Record<string, unknown> }) {
  const sheets = (Array.isArray(payload.sheets) ? payload.sheets : []) as SheetData[];
  const [active, setActive] = useState(0);
  const sheet = sheets[Math.min(active, Math.max(0, sheets.length - 1))];
  const grid = useMemo(() => {
    if (!sheet) return [] as SheetCell[][];
    if (Array.isArray(sheet.cells) && sheet.cells.length) return sheet.cells;
    const rows = Array.isArray(sheet.rows) ? sheet.rows : [];
    return rows.map((row) => (Array.isArray(row) ? row.map((v) => ({ v })) : []));
  }, [sheet]);

  if (!sheet) {
    return <div className="text-xs text-[var(--text-secondary)]">No sheets found in this workbook.</div>;
  }
  const header = grid[0] || [];
  const body = grid.slice(1);
  const widths = Array.isArray(sheet.column_widths) ? sheet.column_widths : [];

  return (
    <div className="space-y-2">
      {sheets.length > 1 && (
        <div className="flex flex-wrap items-center gap-1 rounded-xl border border-[var(--border-subtle)] bg-[var(--bg-secondary)] p-1">
          {sheets.map((item, idx) => (
            <button
              key={`${item.name || "sheet"}-${idx}`}
              type="button"
              onClick={() => setActive(idx)}
              className={`rounded-lg px-2.5 py-1 text-xs font-medium transition-colors ${
                idx === active
                  ? "bg-blue-600 text-white"
                  : "text-[var(--text-secondary)] hover:bg-[var(--bg-hover)] hover:text-[var(--text-primary)]"
              }`}
            >
              {item.name || `Sheet ${idx + 1}`}
            </button>
          ))}
        </div>
      )}
      <div className="flex items-center justify-between gap-2 text-[10px] text-[var(--text-muted)]">
        <span>
          {sheet.name || "Sheet"} · {Math.max(0, grid.length - 1)} data row(s) · {header.length} column(s) · read-only
        </span>
        {Boolean(payload.truncated) && <span className="rounded-full bg-amber-500/15 px-2 py-0.5 text-amber-300">truncated</span>}
      </div>
      <div className="max-h-[68vh] overflow-auto rounded-xl border border-[var(--border-subtle)] bg-[var(--bg-secondary)]">
        <table className="min-w-full border-collapse text-left text-xs">
          <thead className="sticky top-0 z-[1] bg-[#1d1d23]">
            <tr>
              <th className="w-10 border-b border-r border-[var(--border-subtle)] px-2 py-1.5 text-center text-[10px] font-medium text-[var(--text-muted)]">#</th>
              {header.map((cell, idx) => (
                <th
                  key={idx}
                  style={{
                    minWidth: widths[idx] ? Math.min(320, Math.max(64, Number(widths[idx]) * 7)) : 96,
                    textAlign: "left",
                  }}
                  className="border-b border-r border-[var(--border-subtle)] px-2.5 py-2 font-semibold text-[var(--text-primary)]"
                >
                  {cellText(cell) || <span className="text-[var(--text-muted)]">—</span>}
                </th>
              ))}
            </tr>
          </thead>
          <tbody>
            {body.map((row, rIdx) => (
              <tr key={rIdx} className={rIdx % 2 ? "bg-white/[0.015]" : ""}>
                <td className="border-b border-r border-[var(--border-subtle)] px-2 py-1.5 text-center font-mono text-[10px] text-[var(--text-muted)]">
                  {rIdx + 1}
                </td>
                {Array.from({ length: Math.max(header.length, row.length) }).map((_, cIdx) => {
                  const cell = row[cIdx] as SheetCell | undefined;
                  const style = cell && typeof cell === "object" ? cell.s : undefined;
                  return (
                    <td
                      key={cIdx}
                      style={{
                        backgroundColor: style?.bg,
                        color: style?.fg,
                        textAlign: style?.al as "left" | "center" | "right" | undefined,
                      }}
                      className={`max-w-[420px] border-b border-r border-[var(--border-subtle)] px-2.5 py-1.5 align-top whitespace-pre-wrap break-words text-[var(--text-primary)] ${
                        style?.b ? "font-semibold" : ""
                      } ${style?.i ? "italic" : ""} ${style?.u ? "underline" : ""}`}
                    >
                      {cellText(cell)}
                    </td>
                  );
                })}
              </tr>
            ))}
            {!body.length && (
              <tr>
                <td colSpan={header.length + 1} className="px-3 py-6 text-center text-xs text-[var(--text-muted)]">
                  Sheet is empty.
                </td>
              </tr>
            )}
          </tbody>
        </table>
      </div>
    </div>
  );
}

type PdfPayload = {
  pages?: Array<{ page?: number; text?: string }>;
  truncated?: boolean;
};

function PdfViewer({
  payload,
  viewer,
  onPrint,
}: {
  payload: Record<string, unknown>;
  viewer: ViewerPayload;
  onPrint: (path: string) => void;
}) {
  const data = payload as PdfPayload;
  const pages = Array.isArray(data.pages) ? data.pages : [];
  const [mode, setMode] = useState<"pages" | "embed">("pages");
  return (
    <div className="space-y-3">
      <div className="flex flex-wrap items-center justify-between gap-2">
        <div className="flex items-center gap-1 rounded-xl border border-[var(--border-subtle)] bg-[var(--bg-secondary)] p-1">
          <button
            type="button"
            onClick={() => setMode("pages")}
            className={`rounded-lg px-2.5 py-1 text-xs ${mode === "pages" ? "bg-[var(--bg-hover)] text-[var(--text-primary)]" : "text-[var(--text-secondary)]"}`}
          >
            Page cards ({pages.length})
          </button>
          <button
            type="button"
            onClick={() => setMode("embed")}
            className={`rounded-lg px-2.5 py-1 text-xs ${mode === "embed" ? "bg-[var(--bg-hover)] text-[var(--text-primary)]" : "text-[var(--text-secondary)]"}`}
          >
            Embedded
          </button>
        </div>
        <div className="flex items-center gap-1.5">
          {viewer.path && (
            <button
              type="button"
              onClick={() => onPrint(viewer.path!)}
              className="inline-flex items-center gap-1 rounded-lg border border-[var(--border-subtle)] px-2 py-1 text-[11px] text-[var(--text-secondary)] hover:bg-[var(--bg-hover)] hover:text-[var(--text-primary)]"
            >
              <RiPrinterLine size={13} />
              <span>Print</span>
            </button>
          )}
        </div>
      </div>
      {mode === "embed" ? (
        viewer.dataUrl ? (
          <iframe title={viewer.title || "PDF"} src={viewer.dataUrl} className="h-[70vh] w-full rounded-xl border border-[var(--border-subtle)] bg-white" />
        ) : (
          <div className="rounded-xl border border-[var(--border-subtle)] bg-[var(--bg-secondary)] p-4 text-xs text-[var(--text-secondary)]">
            PDF is too large to embed inline ({String(payload.type || "pdf")}). Use Open externally or Print.
          </div>
        )
      ) : (
        <div className="space-y-2.5">
          {pages.map((page, idx) => (
            <article key={idx} className="overflow-hidden rounded-xl border border-[var(--border-subtle)] bg-[var(--bg-secondary)]">
              <header className="flex items-center justify-between border-b border-[var(--border-subtle)] px-3 py-1.5">
                <span className="text-[11px] font-semibold text-[var(--text-primary)]">Page {page.page ?? idx + 1}</span>
                <span className="text-[10px] text-[var(--text-muted)]">{(page.text || "").length} chars</span>
              </header>
              <div className="max-h-80 overflow-auto px-3 py-2.5 text-xs leading-relaxed whitespace-pre-wrap text-[var(--text-secondary)]">
                {page.text || "(no extractable text on this page)"}
              </div>
            </article>
          ))}
          {!pages.length && (
            <div className="rounded-xl border border-[var(--border-subtle)] bg-[var(--bg-secondary)] p-4 text-xs text-[var(--text-secondary)]">
              No text pages extracted. Try Embedded or Open externally.
            </div>
          )}
        </div>
      )}
    </div>
  );
}

type MdBlock =
  | { t: "h"; level?: number; text?: string }
  | { t: "p"; text?: string }
  | { t: "code"; lang?: string; text?: string }
  | { t: "table"; header?: string[]; rows?: string[][]; align?: string[] }
  | { t: "q"; text?: string }
  | { t: "ul" | "ol"; items?: string[] };

function StructuredDocument({ payload }: { payload: Record<string, unknown> }) {
  const blocks = Array.isArray(payload.blocks) ? (payload.blocks as MdBlock[]) : null;
  const sections = Array.isArray(payload.sections) ? (payload.sections as Array<{ heading?: string; text?: string }>) : [];
  return (
    <div className="space-y-3">
      {Boolean(payload.type) && (
        <div className="flex items-center justify-between text-[10px] text-[var(--text-muted)]">
          <span className="uppercase tracking-wider">{String(payload.type)}</span>
          {Boolean(payload.truncated) && <span className="rounded-full bg-amber-500/15 px-2 py-0.5 text-amber-300">truncated</span>}
        </div>
      )}
      {blocks ? (
        <div className="space-y-2.5 rounded-xl border border-[var(--border-subtle)] bg-[var(--bg-secondary)] p-4">
          {blocks.map((block, idx) => {
            if (block.t === "h") {
              const level = Math.min(4, Math.max(1, block.level || 2));
              const cls = level === 1 ? "text-lg font-semibold" : level === 2 ? "text-base font-semibold" : "text-sm font-semibold";
              return (
                <div key={idx} className={`${cls} pt-1 text-[var(--text-primary)]`}>
                  <Markdown text={block.text || ""} />
                </div>
              );
            }
            if (block.t === "code") {
              return <CodeBlock key={idx} code={block.text || ""} language={block.lang || "text"} className="my-0" />;
            }
            if (block.t === "table") {
              const header = block.header || [];
              const rows = block.rows || [];
              return (
                <div key={idx} className="overflow-x-auto rounded-lg border border-[var(--border-subtle)]">
                  <table className="min-w-full text-left text-xs">
                    <thead className="bg-white/5">
                      <tr>
                        {header.map((cell, ci) => (
                          <th key={ci} className="border-b border-[var(--border-subtle)] px-2.5 py-1.5 font-semibold text-[var(--text-primary)]">
                            {cell}
                          </th>
                        ))}
                      </tr>
                    </thead>
                    <tbody>
                      {rows.map((row, ri) => (
                        <tr key={ri} className={ri % 2 ? "bg-white/[0.015]" : ""}>
                          {row.map((cell, ci) => (
                            <td key={ci} className="border-b border-[var(--border-subtle)] px-2.5 py-1.5 text-[var(--text-secondary)]">
                              {cell}
                            </td>
                          ))}
                        </tr>
                      ))}
                    </tbody>
                  </table>
                </div>
              );
            }
            if (block.t === "q") {
              return (
                <blockquote key={idx} className="border-l-2 border-blue-500/60 pl-3 text-xs italic text-[var(--text-secondary)]">
                  {block.text}
                </blockquote>
              );
            }
            if (block.t === "ul" || block.t === "ol") {
              const ListTag = block.t === "ol" ? "ol" : "ul";
              return (
                <ListTag key={idx} className={`space-y-1 pl-5 text-xs text-[var(--text-secondary)] ${block.t === "ol" ? "list-decimal" : "list-disc"}`}>
                  {(block.items || []).map((item, ii) => (
                    <li key={ii}>{item}</li>
                  ))}
                </ListTag>
              );
            }
            return (
              <p key={idx} className="text-xs leading-relaxed whitespace-pre-wrap text-[var(--text-secondary)]">
                {"text" in block ? block.text : ""}
              </p>
            );
          })}
        </div>
      ) : (
        <div className="space-y-3">
          {sections.map((section, idx) => (
            <section key={idx} className="rounded-xl border border-[var(--border-subtle)] bg-[var(--bg-secondary)] p-3.5">
              {section.heading && (
                <h3 className="mb-1.5 text-xs font-semibold text-[var(--text-primary)]">{section.heading}</h3>
              )}
              <div className="text-xs leading-relaxed whitespace-pre-wrap text-[var(--text-secondary)]">{section.text || ""}</div>
            </section>
          ))}
          {!sections.length && <div className="text-xs text-[var(--text-muted)]">Document has no readable sections.</div>}
        </div>
      )}
    </div>
  );
}

function DiffView({ text }: { text: string }) {
  const lines = text.split("\n");
  return (
    <div className="overflow-hidden rounded-xl border border-[var(--border-subtle)] bg-[#0b0b0f]">
      <div className="flex items-center gap-2 border-b border-white/5 px-3 py-1.5 text-[10px] uppercase tracking-wider text-[var(--text-muted)]">
        <span>diff</span>
        <span>· {lines.length} lines</span>
      </div>
      <div className="overflow-x-auto py-1 font-mono text-[11.5px] leading-relaxed">
        {lines.map((line, idx) => {
          let cls = "text-zinc-300";
          let bg = "";
          if (line.startsWith("+") && !line.startsWith("+++")) {
            cls = "text-emerald-300";
            bg = "bg-emerald-500/10";
          } else if (line.startsWith("-") && !line.startsWith("---")) {
            cls = "text-red-300";
            bg = "bg-red-500/10";
          } else if (line.startsWith("@@")) {
            cls = "text-blue-300";
            bg = "bg-blue-500/10";
          } else if (line.startsWith("diff ") || line.startsWith("index ") || line.startsWith("---") || line.startsWith("+++")) {
            cls = "text-zinc-500";
          }
          return (
            <div key={idx} className={`flex px-3 ${bg}`}>
              <span className="mr-3 w-8 shrink-0 select-none text-right text-zinc-600">{idx + 1}</span>
              <span className={`whitespace-pre ${cls}`}>{line || " "}</span>
            </div>
          );
        })}
      </div>
    </div>
  );
}

function JobDetailView({
  detail,
  onJobAction,
  onOpenArtifact,
}: {
  detail: (JobDetailPayload & { loading?: boolean; error?: string }) | null;
  onJobAction: (action: "resume" | "stop" | "pause", id?: string) => void;
  onOpenArtifact: (path: string, title?: string) => void;
}) {
  if (!detail || detail.loading) {
    return (
      <div className="flex h-48 items-center justify-center gap-2 text-xs text-[var(--text-secondary)]">
        <RiRefreshLine size={15} className="animate-spin" />
        <span>Loading job details…</span>
      </div>
    );
  }
  if (detail.error && !detail.events) {
    return (
      <div className="m-3 rounded-xl border border-red-500/25 bg-red-500/10 p-3 text-xs text-red-300">
        {detail.error}
      </div>
    );
  }
  const events = Array.isArray(detail.events) ? detail.events : [];
  const steps = Array.isArray(detail.steps) ? detail.steps : [];
  const status = detail.status || "unknown";
  const report = detail.report || "";
  const waiting = detail.waiting && typeof detail.waiting === "object" ? detail.waiting : null;
  const artifactMatches = useMemo(() => {
    const matches = new Set<string>();
    const re = /(?:^|[\s(`'"])([A-Za-z]:[\\/][^\s)`'"]+|\b[\w.-]+\/[\w./-]+\.(?:xlsx|csv|pdf|docx|pptx|md|txt|png|jpg|json|html))/g;
    let m: RegExpExecArray | null;
    while ((m = re.exec(report)) !== null) {
      const hit = m[1]?.replace(/[.,;:]+$/, "");
      if (hit) matches.add(hit);
    }
    return [...matches].slice(0, 12);
  }, [report]);

  return (
    <div className="space-y-3 p-3">
      <div className="rounded-xl border border-[var(--border-subtle)] bg-[var(--bg-secondary)] p-3.5">
        <div className="flex items-start justify-between gap-2">
          <div className="min-w-0">
            <div className="text-sm font-semibold text-[var(--text-primary)]">{detail.objective || detail.id || "Job"}</div>
            <div className="mt-0.5 font-mono text-[10px] text-[var(--text-muted)]">{detail.id || detail.path || ""}</div>
          </div>
          <span
            className={`shrink-0 rounded-full border px-2 py-0.5 text-[10px] font-semibold uppercase ${
              status === "completed" || status === "done"
                ? "border-emerald-500/30 bg-emerald-500/10 text-emerald-300"
                : status === "failed"
                  ? "border-red-500/30 bg-red-500/10 text-red-300"
                  : status === "waiting"
                    ? "border-amber-500/30 bg-amber-500/10 text-amber-300"
                    : "border-blue-500/30 bg-blue-500/10 text-blue-300"
            }`}
          >
            {status}
          </span>
        </div>
        <div className="mt-3 grid grid-cols-3 gap-2 text-center">
          <div className="rounded-lg bg-[var(--bg-primary)] px-2 py-1.5">
            <div className="text-sm font-semibold tabular-nums">{events.length}</div>
            <div className="text-[10px] text-[var(--text-muted)]">events</div>
          </div>
          <div className="rounded-lg bg-[var(--bg-primary)] px-2 py-1.5">
            <div className="text-sm font-semibold tabular-nums">{steps.length}</div>
            <div className="text-[10px] text-[var(--text-muted)]">steps</div>
          </div>
          <div className="rounded-lg bg-[var(--bg-primary)] px-2 py-1.5">
            <div className="text-sm font-semibold tabular-nums">{detail.id ? "1" : "0"}</div>
            <div className="text-[10px] text-[var(--text-muted)]">workspace</div>
          </div>
        </div>
        <div className="mt-3 flex flex-wrap gap-1.5">
          {detail.id && (
            <>
              <button
                type="button"
                onClick={() => onJobAction("resume", detail.id)}
                className="inline-flex items-center gap-1 rounded-lg bg-blue-600 px-2.5 py-1 text-[11px] font-medium text-white hover:bg-blue-500"
              >
                <RiPlayLine size={12} />
                <span>Resume / Retry</span>
              </button>
              <button
                type="button"
                onClick={() => onJobAction("pause")}
                className="inline-flex items-center gap-1 rounded-lg border border-[var(--border-subtle)] px-2.5 py-1 text-[11px] text-[var(--text-secondary)] hover:bg-[var(--bg-hover)]"
              >
                <RiPauseLine size={12} />
                <span>Pause</span>
              </button>
              <button
                type="button"
                onClick={() => onJobAction("stop")}
                className="inline-flex items-center gap-1 rounded-lg border border-[var(--border-subtle)] px-2.5 py-1 text-[11px] text-[var(--text-secondary)] hover:text-red-300"
              >
                <RiStopCircleLine size={12} />
                <span>Stop</span>
              </button>
            </>
          )}
        </div>
      </div>

      {waiting && (
        <div className="rounded-xl border border-amber-500/25 bg-amber-500/10 p-3 text-xs text-amber-200">
          <div className="font-semibold">Waiting for you</div>
          <div className="mt-1 whitespace-pre-wrap">{String(waiting.step || waiting.reason || waiting.url || "Action needed to continue.")}</div>
        </div>
      )}

      {steps.length > 0 && (
        <section className="rounded-xl border border-[var(--border-subtle)] bg-[var(--bg-secondary)] p-3">
          <div className="mb-2 text-xs font-semibold text-[var(--text-primary)]">Steps</div>
          <div className="space-y-1.5">
            {steps.map((step, idx) => (
              <div key={idx} className="flex items-start justify-between gap-2 rounded-lg bg-[var(--bg-primary)] px-2.5 py-1.5 text-[11px]">
                <div className="min-w-0">
                  <span className="mr-1.5 font-mono text-[10px] text-[var(--text-muted)]">#{String(step.step ?? idx + 1)}</span>
                  <span className="text-[var(--text-secondary)]">{String(step.label || step.title || step.text || step.summary || "step")}</span>
                </div>
                <span
                  className={`shrink-0 text-[10px] font-semibold ${
                    step.status === "completed" || step.status === "done"
                      ? "text-emerald-400"
                      : step.status === "failed" || step.status === "error"
                        ? "text-red-400"
                        : "text-blue-400"
                  }`}
                >
                  {String(step.status || "step")}
                </span>
              </div>
            ))}
          </div>
        </section>
      )}

      {events.length > 0 && (
        <section className="rounded-xl border border-[var(--border-subtle)] bg-[var(--bg-secondary)] p-3">
          <div className="mb-2 text-xs font-semibold text-[var(--text-primary)]">Activity timeline / Agent Monitor</div>
          <div className="relative space-y-2 border-l border-[var(--border-subtle)] pl-3">
            {events.slice(-80).map((ev, idx) => {
              const type = String(ev.type || "event");
              return (
                <div key={idx} className="relative text-[11px]">
                  <span className="absolute -left-[17px] top-1.5 h-2 w-2 rounded-full bg-blue-400" />
                  <div className="flex flex-wrap items-center gap-1.5">
                    <span className="rounded bg-white/5 px-1.5 py-0.5 font-mono text-[10px] text-[var(--text-secondary)]">{type}</span>
                    {typeof ev.status === "string" && (
                      <span className="text-[10px] font-semibold text-[var(--text-muted)]">{ev.status}</span>
                    )}
                    {typeof ev.ts === "string" && <span className="text-[10px] text-[var(--text-muted)]">{ev.ts}</span>}
                  </div>
                  <div className="mt-0.5 break-words text-[var(--text-secondary)]">
                    {String(ev.summary || ev.text || ev.message || ev.phase || ev.label || ev.title || "")}
                  </div>
                </div>
              );
            })}
          </div>
        </section>
      )}

      {report && (
        <section className="rounded-xl border border-[var(--border-subtle)] bg-[var(--bg-secondary)] p-3.5">
          <div className="mb-2 text-xs font-semibold text-[var(--text-primary)]">Report</div>
          <Markdown text={report} />
        </section>
      )}

      {artifactMatches.length > 0 && (
        <section className="rounded-xl border border-[var(--border-subtle)] bg-[var(--bg-secondary)] p-3">
          <div className="mb-2 text-xs font-semibold text-[var(--text-primary)]">Referenced outputs</div>
          <div className="flex flex-wrap gap-1.5">
            {artifactMatches.map((path) => (
              <ArtifactChip key={path} path={path} onOpen={(p) => onOpenArtifact(p)} compact />
            ))}
          </div>
        </section>
      )}
    </div>
  );
}

function LessonStageView({ lesson, onControl }: { lesson: LessonState | null; onControl: (control: string) => void }) {
  if (!lesson || !lesson.url) {
    return (
      <div className="flex h-56 flex-col items-center justify-center gap-2 p-8 text-center">
        <div className="text-sm font-medium text-[var(--text-primary)]">No lesson open</div>
        <div className="max-w-xs text-xs text-[var(--text-secondary)]">
          Ask for an interactive 3D explainer or lesson and it will appear here, with guided walkthrough controls.
        </div>
      </div>
    );
  }
  return (
    <div className="flex h-full min-h-0 flex-col">
      <div className="flex items-center justify-between gap-2 border-b border-[var(--border-subtle)] px-3 py-2">
        <div className="min-w-0">
          <div className="truncate text-xs font-semibold text-[var(--text-primary)]">{lesson.title || "3D Lesson"}</div>
          <div className="text-[10px] text-[var(--text-muted)]">{lesson.mode || "explainer"} stage</div>
        </div>
      </div>
      <div className="relative min-h-[300px] flex-1 bg-black">
        <iframe
          title={lesson.title || "Lesson stage"}
          src={lesson.url}
          className="h-full min-h-[420px] w-full border-0"
          allow="autoplay; fullscreen"
        />
        {lesson.say && (
          <div className="absolute bottom-3 left-3 right-3 rounded-xl border border-white/10 bg-black/75 px-3 py-2 text-xs text-zinc-100 backdrop-blur">
            {lesson.say}
          </div>
        )}
      </div>
      <div className="flex flex-wrap items-center gap-1.5 border-t border-[var(--border-subtle)] bg-[var(--bg-primary)] p-2">
        <button type="button" onClick={() => onControl("pause")} className="inline-flex items-center gap-1 rounded-lg border border-[var(--border-subtle)] px-2 py-1 text-[11px] text-[var(--text-secondary)] hover:bg-[var(--bg-hover)]">
          <RiPauseLine size={12} /> Pause
        </button>
        <button type="button" onClick={() => onControl("resume")} className="inline-flex items-center gap-1 rounded-lg border border-[var(--border-subtle)] px-2 py-1 text-[11px] text-[var(--text-secondary)] hover:bg-[var(--bg-hover)]">
          <RiPlayLine size={12} /> Play
        </button>
        <button type="button" onClick={() => onControl("rewind")} className="inline-flex items-center gap-1 rounded-lg border border-[var(--border-subtle)] px-2 py-1 text-[11px] text-[var(--text-secondary)] hover:bg-[var(--bg-hover)]">
          <RiArrowGoBackLine size={12} /> Rewind
        </button>
        <button type="button" onClick={() => onControl("replay")} className="inline-flex items-center gap-1 rounded-lg border border-[var(--border-subtle)] px-2 py-1 text-[11px] text-[var(--text-secondary)] hover:bg-[var(--bg-hover)]">
          <RiRefreshLine size={12} /> Replay
        </button>
        <button type="button" onClick={() => onControl("slower")} className="inline-flex items-center gap-1 rounded-lg border border-[var(--border-subtle)] px-2 py-1 text-[11px] text-[var(--text-secondary)] hover:bg-[var(--bg-hover)]">
          <span className="text-[11px] leading-none">−</span> Slower
        </button>
        <button type="button" onClick={() => onControl("faster")} className="inline-flex items-center gap-1 rounded-lg border border-[var(--border-subtle)] px-2 py-1 text-[11px] text-[var(--text-secondary)] hover:bg-[var(--bg-hover)]">
          <span className="text-[11px] leading-none">+</span> Faster
        </button>
        <button type="button" onClick={() => onControl("close")} className="ml-auto inline-flex items-center gap-1 rounded-lg border border-red-500/30 px-2 py-1 text-[11px] text-red-300 hover:bg-red-500/10">
          <RiCloseLine size={12} /> Close
        </button>
      </div>
    </div>
  );
}
