import { RiFileExcel2Line, RiFilePdf2Line, RiFilePpt2Line, RiFileTextLine, RiFileWord2Line, RiFolderZipLine, RiImageLine, RiCodeLine } from "@remixicon/react";
import type { ComponentType } from "react";

type ArtifactChipProps = {
  path: string;
  kind?: string;
  title?: string;
  onOpen?: (path: string) => void;
  compact?: boolean;
};

type IconType = ComponentType<{ size?: number | string; className?: string }>;

function describe(kindOrExt: string): { Icon: IconType; tint: string; label: string } {
  const key = kindOrExt.toLowerCase().replace(/^\./, "");
  if (["xlsx", "xls", "excel"].includes(key)) return { Icon: RiFileExcel2Line, tint: "text-emerald-400", label: "XLSX" };
  if (["csv", "tsv"].includes(key)) return { Icon: RiFileExcel2Line, tint: "text-teal-400", label: "CSV" };
  if (["pdf"].includes(key)) return { Icon: RiFilePdf2Line, tint: "text-red-400", label: "PDF" };
  if (["docx", "doc", "word"].includes(key)) return { Icon: RiFileWord2Line, tint: "text-blue-400", label: "DOCX" };
  if (["pptx", "ppt"].includes(key)) return { Icon: RiFilePpt2Line, tint: "text-orange-400", label: "PPTX" };
  if (["png", "jpg", "jpeg", "svg", "webp", "gif"].includes(key)) return { Icon: RiImageLine, tint: "text-fuchsia-400", label: key.toUpperCase() };
  if (["zip", "rar", "7z", "tar", "gz"].includes(key)) return { Icon: RiFolderZipLine, tint: "text-amber-400", label: "ZIP" };
  if (["py", "js", "ts", "tsx", "jsx", "cs", "json", "html", "css", "sh"].includes(key)) return { Icon: RiCodeLine, tint: "text-violet-400", label: key.toUpperCase() };
  return { Icon: RiFileTextLine, tint: "text-sky-400", label: (key || "FILE").toUpperCase().slice(0, 5) };
}

export function ArtifactChip({ path, kind, title, onOpen, compact = false }: ArtifactChipProps) {
  const filename = title || path.split(/[\\/]/).pop() || path;
  const ext = kind || filename.split(".").pop() || "";
  const { Icon, tint, label } = describe(ext);
  return (
    <button
      type="button"
      onClick={() => onOpen?.(path)}
      title={path}
      className={`inline-flex max-w-full items-center gap-2 rounded-xl border border-[var(--border-strong)] bg-[var(--bg-primary)] text-left transition-colors hover:bg-[var(--bg-hover)] ${
        compact ? "px-2 py-1" : "px-2.5 py-1.5"
      }`}
    >
      <span className={`flex h-6 w-6 shrink-0 items-center justify-center rounded-lg bg-white/5 ${tint}`}>
        <Icon size={14} />
      </span>
      <span className="min-w-0">
        <span className="block max-w-[180px] truncate text-xs font-medium text-[var(--text-primary)]">{filename}</span>
        <span className="block text-[9px] font-semibold uppercase tracking-wider text-[var(--text-muted)]">{label}</span>
      </span>
    </button>
  );
}
