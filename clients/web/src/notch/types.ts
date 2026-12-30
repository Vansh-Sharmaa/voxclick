import {
  RiApps2Line,
  RiBookOpenLine,
  RiChat3Line,
  RiFileSearchLine,
  RiFolderOpenLine,
  RiHome4Line,
  RiInboxLine,
  RiSettings3Line,
  RiShieldCheckLine,
  RiSparkling2Line,
  RiTimeLine,
} from "@remixicon/react";
import type { ToolCallStatus } from "@/components/affectui/tool-call-card-clean";
import type { RouteKey, UiPrefs } from "../studio/types";

export type NotchMusic = {
  playing: boolean;
  title: string;
  artist?: string;
};

export type ChatEntry = {
  id: string;
  role: "You" | "VoxClick";
  text: string;
  artifacts?: string[];
  streaming?: boolean;
};

export type ArtifactRef = { path: string; kind?: string; title?: string };

export type NotchState =
  | "idle"
  | "listening"
  | "thinking"
  | "tool"
  | "needs_approval"
  | "streaming"
  | "done"
  | "error";

export type LiveJob = {
  id: string;
  title: string;
  status: string;
  step: number;
  totalSteps: number;
  startedAt: number;
  workspace?: string;
  reportPath?: string;
  waitingStep?: string;
};

export type Peek =
  | { kind: "answer"; text: string; artifacts?: string[]; at: number }
  | { kind: "waiting"; waitingStep: string; jobId?: string; at: number };

export type Toast = { title: string; path: string };

export type AttachedFile = { id: string; name: string };

export type PlanStep = { id: string; title: string; status: string };

export type ToolEntry = {
  id: string;
  name: string;
  summary?: string;
  status: ToolCallStatus;
  startedAt: number;
};

export type WorkspaceNavTarget = "home" | RouteKey;

export const MODE_DESCRIPTIONS: Record<string, string> = {
  "Dry run": "Shows what VoxClick would do without touching your screen.",
  Background: "Runs tasks silently without stealing focus.",
  Drive: "Full autonomous screen & keyboard control.",
  Guide: "Draws step-by-step hints on screen without clicking.",
};

export const ACTIVE_JOB_STATUSES = new Set(["active", "running", "planning", "resuming", "queued"]);
export const WAITING_JOB_STATUSES = new Set(["waiting"]);
export const DONE_JOB_STATUSES = new Set(["done", "completed"]);
export const FAILED_JOB_STATUSES = new Set(["failed", "error", "cancelled", "paused"]);

export const RESIZE_STORAGE_KEY = "voxclick.notch.chatWidth";
export const MIN_CHAT_WIDTH = 640;
export const MAX_CHAT_WIDTH = 1120;
export const PREFS_KEY = "voxclick.studio.prefs.v2";

export const DEFAULT_PREFS: UiPrefs = {
  theme: "dark",
  highContrast: false,
  reducedMotion: false,
  density: "comfortable",
  accent: "blue",
};

export const ACCENT_HEX: Record<UiPrefs["accent"], string> = {
  blue: "#3b82f6",
  emerald: "#10b981",
  violet: "#8b5cf6",
  amber: "#f59e0b",
};

export const WORKSPACE_DATA_KEYS: Record<Exclude<RouteKey, "chat">, string[]> = {
  inbox: ["approvals"],
  runs: ["runs", "activity"],
  artifacts: ["artifacts"],
  skills: ["skills"],
  schedules: ["schedules"],
  memory: ["memory", "lessons"],
  permissions: ["approvals", "connections", "privacy"],
  models: ["usage", "privacy"],
  integrations: ["connections"],
  settings: ["privacy"],
  onboarding: [],
};

export const WORKSPACE_NAV: { id: WorkspaceNavTarget; label: string; icon: typeof RiHome4Line; group: "core" | "manage" }[] = [
  { id: "home", label: "Home", icon: RiHome4Line, group: "core" },
  { id: "chat", label: "Chat", icon: RiChat3Line, group: "core" },
  { id: "inbox", label: "Agent HQ", icon: RiInboxLine, group: "core" },
  { id: "runs", label: "Runs", icon: RiTimeLine, group: "core" },
  { id: "artifacts", label: "Artifacts", icon: RiFolderOpenLine, group: "core" },
  { id: "skills", label: "Skills", icon: RiBookOpenLine, group: "manage" },
  { id: "schedules", label: "Schedules", icon: RiTimeLine, group: "manage" },
  { id: "memory", label: "Memory", icon: RiFileSearchLine, group: "manage" },
  { id: "permissions", label: "Permissions", icon: RiShieldCheckLine, group: "manage" },
  { id: "models", label: "Models", icon: RiSparkling2Line, group: "manage" },
  { id: "integrations", label: "Integrations", icon: RiApps2Line, group: "manage" },
  { id: "settings", label: "Settings", icon: RiSettings3Line, group: "manage" },
];

export function shortTitle(title: string): string {
  const first = (title || "").trim().split(/\s+/)[0] || "job";
  return first.toLowerCase().slice(0, 16);
}

export function formatElapsed(ms: number): string {
  const secs = Math.max(0, Math.floor(ms / 1000));
  if (secs < 60) return `${secs}s`;
  const mins = Math.floor(secs / 60);
  return `${mins}m ${secs % 60}s`;
}

export function baseName(path: string): string {
  const parts = (path || "").split(/[\\/]/);
  return parts[parts.length - 1] || path;
}

export function jobStepLabel(job: LiveJob): string {
  if (WAITING_JOB_STATUSES.has(job.status)) {
    return job.waitingStep ? `waiting · ${job.waitingStep}` : "waiting for you";
  }
  if (job.totalSteps > 0) return `${job.step}/${job.totalSteps} steps`;
  if (job.step > 0) return `${job.step} steps`;
  return "starting";
}

export function readFileBase64(file: File): Promise<string> {
  return new Promise((resolve, reject) => {
    const reader = new FileReader();
    reader.onload = () => {
      const result = String(reader.result || "");
      const comma = result.indexOf(",");
      resolve(comma >= 0 ? result.slice(comma + 1) : result);
    };
    reader.onerror = () => reject(reader.error);
    reader.readAsDataURL(file);
  });
}
