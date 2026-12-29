import { useCallback, useEffect, useMemo, useRef, useState } from "react";
import {
  RiAddLine,
  RiAlertLine,
  RiApps2Line,
  RiArrowRightLine,
  RiAttachment2,
  RiBookOpenLine,
  RiChat3Line,
  RiCheckLine,
  RiCloseLine,
  RiCommandLine,
  RiExternalLinkLine,
  RiFileSearchLine,
  RiFolderOpenLine,
  RiInboxLine,
  RiMicLine,
  RiPlayLine,
  RiRefreshLine,
  RiSendPlane2Fill,
  RiSettings3Line,
  RiShieldCheckLine,
  RiSparkling2Line,
  RiStopCircleLine,
  RiTerminalBoxLine,
  RiTimeLine,
} from "@remixicon/react";
import { ThinkingLoader } from "@/components/affectui/thinking-loader-clean";
import { ToolCallCard, ToolCallGroup } from "@/components/affectui/tool-call-card-clean";
import { DecisionInbox, type Decision } from "@/components/affectui/decision-inbox-clean";
import { SegmentedControl } from "@/components/affectui/segmented-control-clean";
import { ApprovalCard } from "@/components/affectui/approval-card-clean";
import { ArtifactChip } from "@/components/affectui/artifact-chip-clean";
import { UsageMeter } from "@/components/affectui/usage-meter-clean";
import { ToastStack, useToasts } from "@/components/affectui/toaster-clean";
import { Markdown } from "@/components/ui/markdown";
import { CommandMenu, type CommandItem } from "@/components/ui/command-menu";
import { postToHost, type StudioHostEvent, type StudioHostState } from "./bridge";
import { ScreenView } from "./studio/Screens";
import { ViewerPane } from "./studio/Viewer";
import type {
  ActionFeedback,
  ArtifactRef,
  ChatMessage,
  DataMap,
  JobDetailPayload,
  LessonState,
  PendingApproval,
  PlanStep,
  RouteInfo,
  RouteKey,
  SettingKey,
  ToolItem,
  UiPrefs,
  ViewerPayload,
} from "./studio/types";

const PREFS_KEY = "voxclick.studio.prefs.v2";
const DEFAULT_PREFS: UiPrefs = {
  theme: "dark",
  highContrast: false,
  reducedMotion: false,
  density: "comfortable",
  accent: "blue",
};

const ROUTE_META: Record<RouteKey, { label: string; title: string; subtitle: string; icon: typeof RiChat3Line; group: "workspace" | "configure" }> = {
  chat: { label: "Chat", title: "Agent Workspace", subtitle: "Talk or type — route to chat, desktop action, browser task or autonomous job", icon: RiChat3Line, group: "workspace" },
  inbox: { label: "Agent HQ", title: "Agent HQ Inbox", subtitle: "Needs you, running, done and failed jobs and approvals", icon: RiInboxLine, group: "workspace" },
  runs: { label: "Runs", title: "Conversations & Runs", subtitle: "Turn log, local engine runs, activity table and job history", icon: RiTimeLine, group: "workspace" },
  artifacts: { label: "Artifacts", title: "Artifacts", subtitle: "Deliverables across job workspaces with read-only preview", icon: RiFolderOpenLine, group: "workspace" },
  skills: { label: "Skills", title: "Skills & Workflows", subtitle: "Install skills, run workflows, learn new reusable steps", icon: RiBookOpenLine, group: "configure" },
  schedules: { label: "Schedules", title: "Schedules & Routines", subtitle: "Durable background routines with pause, next run and recovery", icon: RiTimeLine, group: "configure" },
  memory: { label: "Memory", title: "Memory & Lessons", subtitle: "Durable facts, learned reflections and verification lessons", icon: RiFileSearchLine, group: "configure" },
  permissions: { label: "Permissions", title: "Permissions & Autonomy", subtitle: "Autonomy dial, blackout, per-tool allow/ask and saved approvals", icon: RiShieldCheckLine, group: "configure" },
  models: { label: "Models & Usage", title: "Models & Usage", subtitle: "Fast and reasoning tiers, fallback chain, token and cost meters", icon: RiSparkling2Line, group: "configure" },
  integrations: { label: "Integrations", title: "Integrations", subtitle: "MCP servers, browser bridge, email and calendar connectors", icon: RiApps2Line, group: "configure" },
  settings: { label: "Settings", title: "Settings", subtitle: "Voice, persona, notch behavior, theme and accessibility", icon: RiSettings3Line, group: "configure" },
  onboarding: { label: "Setup", title: "Setup Guide", subtitle: "Guided stepper with mascot, voice and microphone check", icon: RiCheckLine, group: "configure" },
};

const ROUTE_DATA_KEYS: Record<Exclude<RouteKey, "chat">, string[]> = {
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

const SLASH_COMMANDS = [
  { cmd: "/job ", label: "Run autonomous background job" },
  { cmd: "/explain ", label: "Launch interactive 3D explainer" },
  { cmd: "/rag ", label: "Query local indexed documents" },
  { cmd: "/browser ", label: "Control active Chrome tab" },
  { cmd: "/blackout", label: "Toggle offline privacy blackout" },
];

const WELCOME_MESSAGE: ChatMessage = {
  id: "welcome",
  role: "VoxClick",
  text: "Talk, it clicks. Ask me anything, drop a file, or switch to **Job** to run a long autonomous workflow with verified artifacts and its own workspace.\n\nUse `Ctrl+K` for the command menu, or the sidebar to manage schedules, skills, memory, permissions, models and integrations.",
  nextActions: ["Morning Briefing", "Research a topic & export report", "Explain Binary Search in 3D"],
};

type SubagentItem = {
  id: string;
  label?: string;
  status?: string;
  progress?: number;
  summary?: string;
  result?: string;
  steps?: unknown[];
  tasks?: unknown[];
  [key: string]: unknown;
};

type AttachmentItem = { name: string; path: string };

function loadPrefs(): UiPrefs {
  try {
    const raw = localStorage.getItem(PREFS_KEY);
    if (!raw) return DEFAULT_PREFS;
    const parsed = JSON.parse(raw) as Partial<UiPrefs>;
    return { ...DEFAULT_PREFS, ...parsed };
  } catch {
    return DEFAULT_PREFS;
  }
}

function extractSources(text: string): ChatMessage["sources"] {
  const found: NonNullable<ChatMessage["sources"]> = [];
  const seen = new Set<string>();
  const md = /\[([^\]]+)\]\((https?:\/\/[^\s)]+)\)/g;
  let m: RegExpExecArray | null;
  while ((m = md.exec(text)) !== null) {
    const url = m[2];
    if (seen.has(url)) continue;
    seen.add(url);
    found.push({ title: m[1], url });
    if (found.length >= 8) return found;
  }
  const bare = /\bhttps?:\/\/[^\s)<]+/g;
  while ((m = bare.exec(text)) !== null) {
    const url = m[0].replace(/[.,;:]+$/, "");
    if (seen.has(url)) continue;
    seen.add(url);
    let host = url;
    try {
      host = new URL(url).hostname.replace(/^www\./, "");
    } catch {
      // Keep raw URL as title.
    }
    found.push({ title: host, url });
    if (found.length >= 8) break;
  }
  return found;
}

export default function App() {
  const [route, setRoute] = useState<RouteKey>("chat");
  const [sidebarCollapsed, setSidebarCollapsed] = useState(false);
  const [prompt, setPrompt] = useState("");
  const [mode, setMode] = useState<"Command" | "Dictate" | "Job">("Command");
  const [thinkingPhase, setThinkingPhase] = useState<string | null>(null);
  const [thinkingDone, setThinkingDone] = useState(false);
  const [thinkingStartedAt, setThinkingStartedAt] = useState<number | null>(null);
  const [nowTick, setNowTick] = useState(Date.now());

  const [hostState, setHostState] = useState<StudioHostState>({
    blackout: false,
    voiceOn: true,
    voiceStyle: "nixi",
    captureMode: "default",
    smartRouter: true,
    coreMode: "Command",
    activeApp: "Desktop",
    jobs: [],
  });

  const [messages, setMessages] = useState<ChatMessage[]>([WELCOME_MESSAGE]);
  const [tools, setTools] = useState<ToolItem[]>([]);
  const [decisions, setDecisions] = useState<Decision[]>([]);
  const [approvals, setApprovals] = useState<PendingApproval[]>([]);
  const [planSteps, setPlanSteps] = useState<PlanStep[]>([]);
  const [planJobId, setPlanJobId] = useState<string>("");
  const [routeInfo, setRouteInfo] = useState<RouteInfo | null>(null);
  const [usage, setUsage] = useState({ provider: "", inputTokens: 0, outputTokens: 0 });
  const [liveArtifacts, setLiveArtifacts] = useState<ArtifactRef[]>([]);
  const [subagents, setSubagents] = useState<SubagentItem[]>([]);
  const [verification, setVerification] = useState<{
    ok?: boolean;
    attempt?: number;
    issues?: string[];
    checked?: number | Array<Record<string, unknown>>;
    summary?: string;
  } | null>(null);
  const [jobStartedAt, setJobStartedAt] = useState<number | null>(null);
  const [activeJobId, setActiveJobId] = useState("");
  const [lastJobId, setLastJobId] = useState("");
  const [queuedPrompts, setQueuedPrompts] = useState<string[]>([]);
  const [attachments, setAttachments] = useState<AttachmentItem[]>([]);
  const [listening, setListening] = useState(false);
  const [commandOpen, setCommandOpen] = useState(false);
  const [briefingText, setBriefingText] = useState("Click Refresh to load today's deterministic briefing.");
  const [continuityText, setContinuityText] = useState("Click Refresh to load entity continuity.");
  const [lastPrompt, setLastPrompt] = useState("");

  const [data, setData] = useState<DataMap>({});
  const [actionResult, setActionResult] = useState<ActionFeedback | null>(null);

  const [viewer, setViewer] = useState<ViewerPayload | null>(null);
  const [jobDetail, setJobDetail] = useState<(JobDetailPayload & { loading?: boolean; error?: string }) | null>(null);
  const [lesson, setLesson] = useState<LessonState | null>(null);
  const [viewerOpen, setViewerOpen] = useState(false);
  const [viewerTab, setViewerTab] = useState<"document" | "job" | "lesson">("document");
  const [viewerWidth, setViewerWidth] = useState(560);
  const [uiPrefs, setUiPrefs] = useState<UiPrefs>(loadPrefs);
  const [systemDark, setSystemDark] = useState(() =>
    typeof window !== "undefined" && window.matchMedia ? window.matchMedia("(prefers-color-scheme: dark)").matches : true
  );

  const streamEndRef = useRef<HTMLDivElement>(null);
  const composerRef = useRef<HTMLTextAreaElement>(null);
  const fileInputRef = useRef<HTMLInputElement>(null);
  const hasAutoRouted = useRef(false);
  const routeRef = useRef<RouteKey>(route);
  const dataRef = useRef<DataMap>(data);
  const activeJobRef = useRef("");
  const thinkingRef = useRef(false);
  const { toasts, push: pushToast, dismiss: dismissToast } = useToasts();

  routeRef.current = route;
  dataRef.current = data;
  activeJobRef.current = activeJobId;
  thinkingRef.current = Boolean(thinkingPhase) && !thinkingDone;

  const busy = Boolean(thinkingPhase) && !thinkingDone;
  const hasHost = typeof window !== "undefined" && Boolean(window.chrome?.webview?.postMessage);
  const effectiveTheme = uiPrefs.theme === "system" ? (systemDark ? "dark" : "light") : uiPrefs.theme;
  const tokenTotal = usage.inputTokens + usage.outputTokens;
  const pendingNeeds = approvals.length + (hostState.jobs || []).filter((j) => j.status === "waiting" || j.waiting).length;

  const fetchData = useCallback((key: string) => {
    setData((prev) => ({ ...prev, [key]: { ...(prev[key] || {}), loading: true } }));
    if (!postToHost("fetch_data", { key })) {
      setData((prev) => ({ ...prev, [key]: { loading: false, ok: false, error: "Desktop host unavailable (browser preview)." } }));
    }
  }, []);

  const refreshRoute = useCallback(
    (target: RouteKey) => {
      if (target === "chat") return;
      for (const key of ROUTE_DATA_KEYS[target]) fetchData(key);
    },
    [fetchData]
  );

  const navigate = useCallback(
    (next: RouteKey) => {
      setRoute(next);
      setActionResult(null);
      refreshRoute(next);
    },
    [refreshRoute]
  );

  useEffect(() => {
    try {
      localStorage.setItem(PREFS_KEY, JSON.stringify(uiPrefs));
    } catch {
      // Ignore storage errors (private mode / WebView restrictions).
    }
  }, [uiPrefs]);

  useEffect(() => {
    const mq = window.matchMedia?.("(prefers-color-scheme: dark)");
    if (!mq) return;
    const handler = (ev: MediaQueryListEvent) => setSystemDark(ev.matches);
    mq.addEventListener?.("change", handler);
    return () => mq.removeEventListener?.("change", handler);
  }, []);

  useEffect(() => {
    document.documentElement.setAttribute("data-theme", effectiveTheme);
    document.documentElement.setAttribute("data-contrast", uiPrefs.highContrast ? "high" : "normal");
    document.documentElement.setAttribute("data-reduced-motion", uiPrefs.reducedMotion ? "true" : "false");
  }, [effectiveTheme, uiPrefs.highContrast, uiPrefs.reducedMotion]);

  useEffect(() => {
    if (!busy) return;
    const timer = window.setInterval(() => setNowTick(Date.now()), 500);
    return () => window.clearInterval(timer);
  }, [busy]);

  /* ------------------------------ Host events ------------------------------ */

  useEffect(() => {
    const handleSubagent = (ev: Extract<StudioHostEvent, { type: "subagent" }>) => {
      const id = String(ev.id || ev.label || "subagent");
      setSubagents((prev) => {
        const existing = prev.find((item) => item.id === id);
        const merged: SubagentItem = {
          ...(existing || { id }),
          ...ev,
          id,
          steps: Array.isArray(ev.steps) ? ev.steps : existing?.steps,
          tasks: Array.isArray(ev.tasks) ? ev.tasks : existing?.tasks,
        };
        if (existing) {
          return prev.map((item) => (item.id === id ? merged : item));
        }
        return [...prev, merged];
      });
    };

    const handler = (ev: StudioHostEvent) => {
      if (!ev || typeof ev !== "object") return;
      switch (ev.type) {
        case "state": {
          const payload = ev.payload || {};
          setHostState((prev) => ({ ...prev, ...payload }));
          if (!hasAutoRouted.current && payload.onboarded === false) {
            hasAutoRouted.current = true;
            setRoute("onboarding");
          } else if (payload.onboarded !== undefined) {
            hasAutoRouted.current = true;
          }
          break;
        }
        case "token": {
          if (!ev.delta) break;
          const streamId = ev.id || "streaming";
          setThinkingPhase((prev) => prev || "Writing response…");
          setThinkingDone(false);
          setThinkingStartedAt((prev) => prev ?? Date.now());
          setMessages((prev) => {
            const idx = prev.findIndex((m) => m.id === streamId);
            if (idx >= 0) {
              const copy = [...prev];
              copy[idx] = { ...copy[idx], text: copy[idx].text + ev.delta, streaming: true };
              return copy;
            }
            return [...prev, { id: streamId, role: "VoxClick" as const, text: ev.delta, streaming: true }];
          });
          break;
        }
        case "message": {
          setThinkingPhase(null);
          setThinkingDone(true);
          setMessages((prev) => [
            ...(ev.role === "VoxClick" ? prev.filter((m) => !m.streaming) : prev),
            {
              id: ev.id || `${Date.now()}-${Math.random()}`,
              role: ev.role,
              text: ev.text,
              sources: ev.role === "VoxClick" ? extractSources(ev.text) : undefined,
            },
          ]);
          break;
        }
        case "phase": {
          setThinkingPhase(ev.done ? null : ev.phase);
          setThinkingDone(Boolean(ev.done));
          if (!ev.done) setThinkingStartedAt((prev) => prev ?? Date.now());
          break;
        }
        case "tool": {
          setTools((prev) => {
            const idx = prev.findIndex((t) => t.id === ev.id);
            const item: ToolItem = {
              id: ev.id,
              name: ev.name,
              summary: ev.summary,
              status: ev.status,
              args: ev.args,
              result: ev.result,
              error: ev.error,
              duration: ev.duration,
              startedAt: idx >= 0 ? prev[idx].startedAt : Date.now(),
            };
            if (idx >= 0) {
              const copy = [...prev];
              copy[idx] = item;
              return copy;
            }
            return [...prev, item];
          });
          break;
        }
        case "result": {
          setThinkingPhase(null);
          setThinkingDone(true);
          setLiveArtifacts([]);
          setVerification(ev.verification || null);
          if (ev.job_id) {
            setLastJobId(ev.job_id);
            setPlanJobId(ev.job_id);
          }
          setJobStartedAt(null);
          setActiveJobId("");
          const finalText = ev.answer || "";
          const explicitSources = (ev as unknown as { sources?: ChatMessage["sources"] }).sources;
          setMessages((prev) => [
            ...prev.filter((m) => !m.streaming),
            {
              id: `res-${Date.now()}`,
              role: "VoxClick",
              text: finalText,
              artifacts: ev.artifacts,
              nextActions: ev.nextActions,
              jobId: ev.job_id,
              title: ev.title,
              status: ev.status,
              waiting: ev.waiting || null,
              workspace: ev.workspace,
              report: ev.report,
              verification: ev.verification || null,
              costUsd: ev.cost_usd,
              sources: explicitSources && explicitSources.length ? explicitSources : extractSources(finalText),
            },
          ]);
          if (ev.waiting) {
            pushToast({ title: "Waiting for you", message: ev.waiting.step || ev.waiting.reason || "Manual step needed to continue.", tone: "warning" });
          }
          if (ev.job_id) {
            postToHost("refresh_jobs");
          }
          break;
        }
        case "route":
          setRouteInfo({
            intent: ev.intent,
            execution: ev.execution,
            title: ev.title,
            goal: ev.goal,
            reason: ev.reason,
          });
          if (ev.execution === "job") {
            setThinkingPhase("Spawning autonomous agent…");
            setThinkingStartedAt((prev) => prev ?? Date.now());
            setJobStartedAt((prev) => prev ?? Date.now());
          }
          break;
        case "plan": {
          const steps = ev.steps || [];
          setPlanSteps(steps);
          if (ev.jobId) {
            setPlanJobId(ev.jobId);
            setActiveJobId((prev) => prev || ev.jobId || "");
            setLastJobId(ev.jobId);
          }
          setJobStartedAt((prev) => prev ?? Date.now());
          break;
        }
        case "plan_updated": {
          if (Array.isArray(ev.steps) && ev.steps.length) {
            setPlanSteps((prev) =>
              ev.steps!.map((title, idx) => ({
                id: prev[idx]?.id || `step-${idx + 1}`,
                title: String(title),
                status: prev[idx]?.status || "pending",
              }))
            );
            pushToast({ title: "Plan updated", message: `${ev.steps.length} step(s) queued`, tone: "success" });
          }
          break;
        }
        case "job": {
          if (ev.id) {
            setActiveJobId((prev) => (["active", "running", "planning", "queued", "resuming"].includes(ev.status) ? ev.id : prev === ev.id ? "" : prev));
            setLastJobId(ev.id);
            if (ev.status === "waiting" || ev.status === "paused") setPlanJobId(ev.id);
          }
          setHostState((state) => {
            const existing = state.jobs.find((j) => j.id === ev.id);
            const updated = {
              id: ev.id,
              title: ev.title || existing?.title || ev.id,
              status: ev.status,
              updatedAt: "just now",
              reportPath: ev.report || existing?.reportPath,
              folderPath: ev.workspace || existing?.folderPath,
              step: existing?.step,
              waiting: ev.status === "waiting",
              waitingStep: ev.status === "waiting" ? existing?.waitingStep : undefined,
              routine: existing?.routine,
            };
            return {
              ...state,
              jobs: [updated, ...state.jobs.filter((j) => j.id !== ev.id)].slice(0, 24),
            };
          });
          if (ev.status === "waiting") {
            setThinkingPhase(null);
            setThinkingDone(true);
            pushToast({ title: "Job waiting for you", message: ev.title || ev.id, tone: "warning" });
          } else if (["done", "completed"].includes(ev.status)) {
            if (routeRef.current === "inbox" || routeRef.current === "runs") refreshRoute(routeRef.current);
          } else if (["failed", "error", "cancelled"].includes(ev.status)) {
            pushToast({ title: "Job stopped", message: ev.error || ev.title || ev.id, tone: "error" });
            setJobStartedAt(null);
          } else if (["paused"].includes(ev.status)) {
            setThinkingPhase(null);
            setThinkingDone(true);
            pushToast({ title: "Job paused", message: ev.title || ev.id, tone: "info" });
          }
          break;
        }
        case "artifact": {
          const filename = ev.title || ev.path.split(/[\\/]/).pop() || ev.path;
          setLiveArtifacts((prev) =>
            prev.some((a) => a.path === ev.path) ? prev : [...prev, { path: ev.path, kind: ev.kind, title: ev.title }]
          );
          pushToast({ title: "Artifact ready", message: filename, tone: "success" });
          break;
        }
        case "approval": {
          const id = ev.id || "approval";
          const secs = typeof ev.countdown === "number" && ev.countdown > 0 ? ev.countdown : 90;
          setApprovals((prev) => [
            ...prev.filter((a) => a.id !== id),
            {
              id,
              title: ev.title,
              tool: ev.tool,
              detail: ev.detail,
              risk: ev.risk,
              countdown: secs,
              deadline: Date.now() + secs * 1000,
            },
          ]);
          pushToast({ title: "Approval needed", message: ev.detail || ev.title || "Action waiting for approval", tone: "warning" });
          break;
        }
        case "approval_resolved":
          setApprovals((prev) => prev.filter((a) => a.id !== ev.id));
          break;
        case "model":
          setUsage((prev) => ({
            provider: ev.provider || prev.provider,
            inputTokens: (ev.input_tokens || 0) > 0 ? ev.input_tokens || 0 : prev.inputTokens,
            outputTokens: (ev.output_tokens || 0) > 0 ? ev.output_tokens || 0 : prev.outputTokens,
          }));
          break;
        case "verification": {
          const info = {
            ok: ev.ok,
            attempt: ev.attempt,
            issues: ev.issues,
            checked: ev.checked,
            summary: ev.summary,
          };
          setVerification(info);
          pushToast({
            title: ev.ok ? "Verification passed" : "Verification failed",
            message: ev.summary || (ev.issues && ev.issues[0]) || `${ev.checked ?? 0} check(s)`,
            tone: ev.ok ? "success" : "warning",
          });
          break;
        }
        case "subagent":
          handleSubagent(ev);
          break;
        case "viewer": {
          setViewer(ev as ViewerPayload);
          setViewerOpen(true);
          setViewerTab("document");
          break;
        }
        case "job_detail": {
          setViewerOpen(true);
          setViewerTab("job");
          if (ev.ok === false) {
            setJobDetail((prev) => ({ ...(prev || {}), id: ev.id, loading: false, error: ev.error || "Could not load job." }));
          } else {
            const payload = (ev.payload || {}) as JobDetailPayload;
            setJobDetail({ ...payload, id: payload.id || ev.id, loading: false });
          }
          break;
        }
        case "data": {
          setData((prev) => ({
            ...prev,
            [ev.key]: { loading: false, ok: ev.ok !== false, payload: ev.payload, error: ev.error },
          }));
          break;
        }
        case "action_result": {
          setActionResult({
            ok: ev.ok,
            action: ev.action,
            message: ev.message,
            detail: ev.detail,
            payload: ev.payload,
            at: Date.now(),
          });
          if (ev.ok === false) {
            pushToast({ title: "Action failed", message: ev.detail || ev.message || "Request failed", tone: "error" });
          } else if (ev.message) {
            pushToast({ title: "Done", message: ev.message, tone: "success" });
          }
          break;
        }
        case "lesson": {
          if (ev.action === "close" || ev.active === false) {
            setLesson((prev) => ({ ...(prev || {}), active: false, url: ev.url ?? prev?.url, title: ev.title ?? prev?.title }));
          } else {
            setLesson((prev) => ({
              ...(prev || {}),
              ...ev,
              active: ev.active !== false,
            }));
            setViewerOpen(true);
            setViewerTab("lesson");
          }
          break;
        }
        case "attachment": {
          if (ev.name && ev.path) {
            setAttachments((prev) => [...prev.filter((a) => a.path !== ev.path), { name: ev.name!, path: ev.path! }]);
            pushToast({ title: "Attached", message: ev.name, tone: "info" });
          }
          break;
        }
        case "listening":
          setListening(Boolean(ev.active));
          break;
        case "decision":
          setDecisions((prev) => [
            ...prev.filter((d) => d.id !== ev.id),
            { id: ev.id, title: ev.title, detail: ev.detail, primary: ev.primary, secondary: ev.secondary },
          ]);
          break;
        case "briefing":
          setBriefingText(ev.text);
          if (ev.text) {
            setMessages((prev) => [
              ...prev,
              { id: `briefing-${Date.now()}`, role: "VoxClick", text: `**Morning briefing**\n\n${ev.text}` },
            ]);
          }
          break;
        case "continuity":
          setContinuityText(ev.text);
          if (ev.text) {
            setMessages((prev) => [
              ...prev,
              { id: `continuity-${Date.now()}`, role: "VoxClick", text: `**Continuity**\n\n${ev.text}` },
            ]);
          }
          break;
        case "error": {
          const message = ev.message || ev.error || "Something went wrong.";
          setThinkingPhase(null);
          setThinkingDone(true);
          setThinkingStartedAt(null);
          setJobStartedAt(null);
          setActiveJobId("");
          setMessages((prev) => [
            ...prev.filter((m) => !m.streaming),
            { id: `err-${Date.now()}`, role: "VoxClick", text: message },
          ]);
          pushToast({ title: "Action failed", message, tone: "error" });
          break;
        }
        case "done": {
          setThinkingPhase(null);
          setThinkingDone(true);
          setThinkingStartedAt(null);
          setJobStartedAt(null);
          setActiveJobId("");
          if (ev.status && ["failed", "error", "cancelled", "paused"].includes(ev.status)) {
            pushToast({ title: "Run finished", message: ev.status, tone: "warning" });
          }
          if (ev.job_id && ["inbox", "runs"].includes(routeRef.current)) refreshRoute(routeRef.current);
          break;
        }
      }
    };

    window.__voxclickDispatch = handler;
    postToHost("studio_ready");
    return () => {
      delete window.__voxclickDispatch;
    };
  }, [pushToast, refreshRoute]);

  useEffect(() => {
    streamEndRef.current?.scrollIntoView({ behavior: uiPrefs.reducedMotion ? "auto" : "smooth" });
  }, [messages, tools, thinkingPhase, liveArtifacts, subagents, verification, uiPrefs.reducedMotion]);

  /* ------------------------------ Queue draining ------------------------------ */

  const sendPromptRef = useRef<(overrideText?: string, options?: { fromQueue?: boolean }) => void>(() => undefined);

  useEffect(() => {
    if (busy || !queuedPrompts.length) return;
    const timer = window.setTimeout(() => {
      const next = queuedPrompts[0];
      setQueuedPrompts((prev) => prev.slice(1));
      sendPromptRef.current(next, { fromQueue: true });
    }, 350);
    return () => window.clearTimeout(timer);
  }, [busy, queuedPrompts]);

  /* ------------------------------ Actions ------------------------------ */

  const applyHostSetting = useCallback((key: SettingKey, value: string | boolean) => {
    setHostState((prev) => ({ ...prev, [key]: value }));
    postToHost("update_setting", { key, value });
  }, []);

  const updateUiPref = useCallback(<K extends keyof UiPrefs>(key: K, value: UiPrefs[K]) => {
    setUiPrefs((prev) => ({ ...prev, [key]: value }));
  }, []);

  const handleApprove = useCallback(
    (id: string, decision: "allow" | "deny" | "always") => {
      postToHost("approval_respond", { id, decision });
      setApprovals((prev) => prev.filter((a) => a.id !== id));
      pushToast({
        title: decision === "deny" ? "Denied" : decision === "always" ? "Always allowed" : "Approved",
        message: "Decision sent to the engine.",
        tone: decision === "deny" ? "info" : "success",
      });
    },
    [pushToast]
  );

  const openArtifactView = useCallback((path: string, title?: string) => {
    if (!path) return;
    if (/^https?:\/\//i.test(path)) {
      if (!postToHost("open_url", { url: path })) window.open(path, "_blank", "noopener,noreferrer");
      return;
    }
    setViewer({ path, title, kind: "loading" });
    setViewerOpen(true);
    setViewerTab("document");
    postToHost("view_artifact", { path, title });
  }, []);

  const openExternal = useCallback((path: string) => {
    if (!path) return;
    if (/^https?:\/\//i.test(path)) {
      if (!postToHost("open_url", { url: path })) window.open(path, "_blank", "noopener,noreferrer");
      return;
    }
    postToHost("open_artifact", { path });
  }, []);

  const viewJob = useCallback((id: string) => {
    if (!id) return;
    setJobDetail({ id, loading: true });
    setViewerOpen(true);
    setViewerTab("job");
    postToHost("view_job", { id });
  }, []);

  const resumeJob = useCallback(
    (id?: string) => {
      const target = id || lastJobId || activeJobId;
      if (!target) {
        pushToast({ title: "Nothing to resume", message: "No job selected.", tone: "info" });
        return;
      }
      setJobDetail((prev) => (prev ? { ...prev, loading: true } : prev));
      postToHost("job_resume", { id: target });
      if (!postToHost("view_job", { id: target })) {
        // Keep the resume call above as the source of truth.
      } else {
        setViewerOpen(true);
        setViewerTab("job");
      }
      pushToast({ title: "Resuming job", message: target, tone: "info" });
    },
    [activeJobId, lastJobId, pushToast]
  );

  const jobAction = useCallback(
    (action: "resume" | "stop" | "pause", id?: string) => {
      if (action === "resume") {
        resumeJob(id);
        return;
      }
      postToHost(action === "pause" ? "job_pause" : "job_stop");
      pushToast({ title: action === "pause" ? "Pausing job…" : "Stopping job…", tone: "info" });
    },
    [pushToast, resumeJob]
  );

  const lessonControl = useCallback((control: string) => {
    postToHost("lesson_control", { control });
    if (control === "close") {
      setLesson((prev) => (prev ? { ...prev, active: false } : prev));
    }
  }, []);

  const sendPrompt = useCallback(
    (overrideText?: string, options?: { fromQueue?: boolean }) => {
      const raw = (overrideText ?? prompt).trim();
      if (!raw) return;
      if (raw.toLowerCase() === "/blackout") {
        applyHostSetting("blackout", !hostState.blackout);
        if (!overrideText) setPrompt("");
        pushToast({ title: hostState.blackout ? "Blackout disabled" : "Blackout enabled", tone: "info" });
        return;
      }

      if (thinkingRef.current && options?.fromQueue !== true) {
        setQueuedPrompts((prev) => [...prev, raw]);
        if (!overrideText) setPrompt("");
        pushToast({ title: "Queued", message: "Will send after the current run finishes.", tone: "info" });
        return;
      }

      setMessages((prev) => [...prev, { id: `u-${Date.now()}`, role: "You", text: raw }]);
      if (!overrideText) setPrompt("");
      setLastPrompt(raw);

      const isJob = mode === "Job" || raw.toLowerCase().startsWith("/job ") || raw.toLowerCase().startsWith("job:");
      setThinkingPhase(isJob ? "Starting autonomous job…" : "Thinking…");
      setThinkingDone(false);
      setThinkingStartedAt(Date.now());
      setNowTick(Date.now());
      setLiveArtifacts([]);
      setPlanSteps([]);
      setPlanJobId("");
      setActiveJobId("");
      setRouteInfo(null);
      setSubagents([]);
      setVerification(null);
      setJobStartedAt(isJob ? Date.now() : null);

      const posted = postToHost("submit_prompt", { text: raw, mode: isJob ? "Job" : mode });
      if (!posted) {
        window.setTimeout(() => {
          setThinkingPhase(null);
          setThinkingDone(true);
          setMessages((prev) => [
            ...prev,
            {
              id: `a-${Date.now()}`,
              role: "VoxClick",
              text: `**Preview mode:** received “${raw}”. Run the Windows host to route requests to the local brain, tools and autonomous jobs.`,
            },
          ]);
        }, 450);
      }
    },
    [applyHostSetting, hostState.blackout, mode, prompt, pushToast]
  );
  sendPromptRef.current = sendPrompt;

  const steerActive = useCallback(() => {
    const note = prompt.trim();
    if (!note) return;
    const target = activeJobId || lastJobId;
    if (!target) {
      pushToast({ title: "No active job", message: "Steering applies while a job is running.", tone: "info" });
      return;
    }
    postToHost("steer_prompt", { id: target, text: note });
    setPrompt("");
    pushToast({ title: "Steer sent", message: "The agent will apply your note on the next step.", tone: "info" });
  }, [activeJobId, lastJobId, prompt, pushToast]);

  const stopActive = useCallback(() => {
    postToHost("job_stop");
    setQueuedPrompts([]);
    setThinkingPhase(null);
    setThinkingDone(true);
    setJobStartedAt(null);
    setActiveJobId("");
  }, []);

  const resetSession = useCallback(() => {
    setMessages([{ ...WELCOME_MESSAGE, id: `welcome-${Date.now()}` }]);
    setTools([]);
    setDecisions([]);
    setPlanSteps([]);
    setPlanJobId("");
    setPlanSteps([]);
    setRouteInfo(null);
    setLiveArtifacts([]);
    setSubagents([]);
    setVerification(null);
    setThinkingPhase(null);
    setThinkingDone(false);
    setThinkingStartedAt(null);
    setJobStartedAt(null);
    setActiveJobId("");
    setQueuedPrompts([]);
    setRoute("chat");
    window.setTimeout(() => composerRef.current?.focus(), 40);
  }, []);

  const handleFiles = useCallback(
    (files: FileList | null) => {
      if (!files || !files.length) return;
      if (!hasHost) {
        pushToast({ title: "Attachments need the desktop app", message: "Browser preview cannot upload files to the host.", tone: "warning" });
        return;
      }
      Array.from(files).forEach((file) => {
        const reader = new FileReader();
        reader.onload = () => {
          const dataUrl = typeof reader.result === "string" ? reader.result : "";
          if (!dataUrl) return;
          postToHost("attach_upload", { name: file.name, dataBase64: dataUrl });
        };
        reader.onerror = () => pushToast({ title: "Could not read file", message: file.name, tone: "error" });
        reader.readAsDataURL(file);
      });
    },
    [hasHost, pushToast]
  );

  /* ------------------------------ Keyboard shortcuts ------------------------------ */

  useEffect(() => {
    const onKey = (event: KeyboardEvent) => {
      const mod = event.ctrlKey || event.metaKey;
      if (mod && event.key.toLowerCase() === "k") {
        event.preventDefault();
        setCommandOpen((v) => !v);
        return;
      }
      if (mod && event.key.toLowerCase() === "b") {
        event.preventDefault();
        setSidebarCollapsed((v) => !v);
        return;
      }
      if (mod && event.key.toLowerCase() === "n") {
        event.preventDefault();
        resetSession();
        return;
      }
      if (mod && event.shiftKey && event.key.toLowerCase() === "l") {
        event.preventDefault();
        setViewerOpen((v) => !v);
      }
    };
    window.addEventListener("keydown", onKey);
    return () => window.removeEventListener("keydown", onKey);
  }, [resetSession]);

  useEffect(() => {
    if (route !== "chat") refreshRoute(route);
  }, [route, refreshRoute]);

  /* ------------------------------ Viewer resizing ------------------------------ */

  const startResize = useCallback((event: React.MouseEvent) => {
    event.preventDefault();
    const onMove = (move: MouseEvent) => {
      const nextWidth = Math.min(Math.max(360, window.innerWidth - move.clientX), Math.max(420, window.innerWidth - 420));
      setViewerWidth(nextWidth);
    };
    const onUp = () => {
      window.removeEventListener("mousemove", onMove);
      window.removeEventListener("mouseup", onUp);
      document.body.style.cursor = "";
    };
    document.body.style.cursor = "col-resize";
    window.addEventListener("mousemove", onMove);
    window.addEventListener("mouseup", onUp);
  }, []);

  useEffect(() => {
    if (!viewerOpen) return;
    const clamp = () => {
      const maxWidth = Math.max(360, window.innerWidth - 460);
      setViewerWidth((w) => Math.min(Math.max(360, w), maxWidth));
    };
    window.addEventListener("resize", clamp);
    return () => window.removeEventListener("resize", clamp);
  }, [viewerOpen]);

  /* ------------------------------ Command menu ------------------------------ */

  const commands = useMemo<CommandItem[]>(() => {
    const nav: CommandItem[] = (Object.keys(ROUTE_META) as RouteKey[]).map((key) => ({
      id: `nav-${key}`,
      label: `Go to ${ROUTE_META[key].label}`,
      group: "Navigate",
      hint: ROUTE_META[key].subtitle,
      keywords: key,
      run: () => navigate(key),
    }));
    return [
      ...nav,
      {
        id: "new-chat",
        label: "New Chat Session",
        group: "Actions",
        hint: "Reset conversation view (Ctrl+N)",
        run: resetSession,
      },
      {
        id: "job-prefix",
        label: "Start Autonomous Job Prompt",
        group: "Actions",
        hint: "Switch composer to Job mode",
        keywords: "background agent autonomous",
        run: () => {
          setRoute("chat");
          setMode("Job");
          setPrompt("");
          window.setTimeout(() => composerRef.current?.focus(), 30);
        },
      },
      {
        id: "blackout",
        label: hostState.blackout ? "Disable Blackout Privacy Mode" : "Enable Blackout Privacy Mode",
        group: "Privacy",
        keywords: "offline local",
        run: () => applyHostSetting("blackout", !hostState.blackout),
      },
      {
        id: "voice",
        label: hostState.voiceOn ? "Mute Spoken Replies" : "Unmute Spoken Replies",
        group: "Privacy",
        run: () => {
          applyHostSetting("voiceOn", !hostState.voiceOn);
          postToHost("toggle_voice");
        },
      },
      {
        id: "attach",
        label: "Attach a File",
        group: "Actions",
        keywords: "upload pdf excel",
        run: () => fileInputRef.current?.click(),
      },
      { id: "snip", label: "Ask Screen / Snip", group: "Actions", run: () => postToHost("ask_screen") },
      {
        id: "refresh",
        label: "Refresh Current Screen Data",
        group: "Actions",
        hint: route,
        run: () => refreshRoute(route),
      },
      {
        id: "briefing",
        label: "Load Morning Briefing & Continuity",
        group: "Actions",
        run: () => {
          postToHost("fetch_briefing");
          postToHost("fetch_continuity");
          pushToast({ title: "Briefing requested", message: "Morning briefing and continuity will appear in chat context.", tone: "info" });
        },
      },
      {
        id: "refresh-jobs",
        label: "Refresh Jobs",
        group: "Actions",
        hint: "Reload workspaces",
        run: () => postToHost("refresh_jobs"),
      },
      {
        id: "native-settings",
        label: "Open Native Settings",
        group: "Actions",
        hint: "Providers, API keys, shortcuts",
        run: () => postToHost("open_native_settings"),
      },
      {
        id: "viewer-toggle",
        label: viewerOpen ? "Close Right Viewer Pane" : "Open Right Viewer Pane",
        group: "Layout",
        hint: "Ctrl+Shift+L",
        run: () => setViewerOpen((v) => !v),
      },
      {
        id: "sidebar-toggle",
        label: sidebarCollapsed ? "Expand Sidebar" : "Collapse Sidebar",
        group: "Layout",
        hint: "Ctrl+B",
        run: () => setSidebarCollapsed((v) => !v),
      },
    ];
  }, [
    applyHostSetting,
    hostState.blackout,
    hostState.voiceOn,
    navigate,
    pushToast,
    refreshRoute,
    resetSession,
    route,
    sidebarCollapsed,
    viewerOpen,
  ]);

  /* ------------------------------ Computed ------------------------------ */

  const meta = ROUTE_META[route];
  const showSlash = prompt.startsWith("/");
  const elapsedSeconds = thinkingStartedAt ? Math.max(0, Math.floor((nowTick - thinkingStartedAt) / 1000)) : 0;
  const chatTools = tools;
  const anyRunningTools = tools.some((t) => t.status === "running");
  const screenProps = {
    route: route === "chat" ? ("inbox" as const) : route,
    host: hostState,
    data,
    actionResult,
    pendingApprovals: approvals,
    onRefresh: (key: string) => fetchData(key),
    onAction: (action: string, payload?: Record<string, unknown>) => postToHost(action, payload || {}),
    onSetting: applyHostSetting,
    onOpenArtifact: openArtifactView,
    onViewJob: viewJob,
    onResumeJob: resumeJob,
    onApprove: handleApprove,
    onNavigate: navigate,
    uiPrefs,
    onUiPref: updateUiPref,
  };

  const themeStyle = {
    "--accent": uiPrefs.accent === "violet" ? "#8b5cf6" : uiPrefs.accent === "emerald" ? "#10b981" : uiPrefs.accent === "amber" ? "#f59e0b" : "#3b82f6",
  } as React.CSSProperties;

  const navItems = (Object.keys(ROUTE_META) as RouteKey[]).map((key) => ({ key, ...ROUTE_META[key] }));
  const renderNavButton = (item: (typeof navItems)[number]) => {
    const Icon = item.icon;
    const active = route === item.key;
    const badge =
      item.key === "inbox" && pendingNeeds > 0
        ? pendingNeeds
        : item.key === "schedules" && (data.schedules?.payload as unknown[] | undefined)?.length
          ? (data.schedules?.payload as unknown[]).length
          : item.key === "artifacts" && (data.artifacts?.payload as { files?: unknown[] } | undefined)?.files?.length
            ? (data.artifacts?.payload as { files: unknown[] }).files.length
            : undefined;
    return (
      <button
        key={item.key}
        type="button"
        onClick={() => navigate(item.key)}
        title={sidebarCollapsed ? item.label : undefined}
        className={`group flex w-full items-center gap-2.5 rounded-xl px-2.5 py-2 text-left text-xs font-medium transition-colors ${
          active
            ? "border border-[var(--border-subtle)] bg-[var(--bg-secondary)] text-[var(--text-primary)]"
            : "border border-transparent text-[var(--text-secondary)] hover:bg-[var(--bg-hover)] hover:text-[var(--text-primary)]"
        } ${sidebarCollapsed ? "justify-center" : ""}`}
      >
        <Icon size={16} className={active ? "text-blue-400" : ""} />
        {!sidebarCollapsed && (
          <>
            <span className="flex-1 truncate">{item.label}</span>
            {typeof badge === "number" && badge > 0 && (
              <span className="rounded-full bg-white/10 px-1.5 py-0.5 text-[10px] tabular-nums text-[var(--text-secondary)]">{badge}</span>
            )}
          </>
        )}
        {sidebarCollapsed && typeof badge === "number" && badge > 0 && (
          <span className="absolute right-2 top-1 h-1.5 w-1.5 rounded-full bg-blue-400" />
        )}
      </button>
    );
  };

  return (
    <div
      className="flex h-screen w-screen overflow-hidden bg-[var(--bg-full)] text-[var(--text-primary)]"
      data-theme={effectiveTheme}
      data-accent={uiPrefs.accent}
      data-contrast={uiPrefs.highContrast ? "high" : "normal"}
      data-density={uiPrefs.density}
      data-reduced-motion={uiPrefs.reducedMotion ? "true" : "false"}
      style={themeStyle}
    >
      {/* Sidebar */}
      <aside
        className={`flex shrink-0 flex-col border-r border-[var(--border-subtle)] bg-[var(--bg-primary)] transition-[width] duration-200 ${
          sidebarCollapsed ? "w-14" : "w-60"
        }`}
      >
        <div className={`flex items-center border-b border-[var(--border-subtle)] py-3.5 ${sidebarCollapsed ? "justify-center px-1" : "justify-between px-3.5"}`}>
          {!sidebarCollapsed && (
            <div className="flex min-w-0 items-center gap-2.5">
              <div className="flex h-8 w-8 shrink-0 items-center justify-center rounded-xl border border-blue-500/30 bg-blue-500/15 text-blue-400">
                <RiSparkling2Line size={17} />
              </div>
              <div className="min-w-0">
                <div className="truncate text-sm font-semibold tracking-tight">VoxClick</div>
                <div className="truncate text-[10.5px] text-[var(--text-muted)]">Talk, it clicks</div>
              </div>
            </div>
          )}
          <button
            type="button"
            onClick={() => setSidebarCollapsed((v) => !v)}
            title={sidebarCollapsed ? "Expand sidebar (Ctrl+B)" : "Collapse sidebar (Ctrl+B)"}
            className="flex h-7 w-7 shrink-0 items-center justify-center rounded-lg border border-[var(--border-subtle)] text-xs text-[var(--text-secondary)] hover:bg-[var(--bg-hover)] hover:text-[var(--text-primary)]"
          >
            {sidebarCollapsed ? "›" : "‹"}
          </button>
        </div>

        <div className="flex-1 overflow-y-auto p-2">
          {!sidebarCollapsed && <div className="mb-1 px-2 text-[10px] font-semibold uppercase tracking-wider text-[var(--text-muted)]">Workspace</div>}
          <nav className="flex flex-col gap-0.5">
            {sidebarCollapsed && (
              <button
                type="button"
                onClick={() => setCommandOpen(true)}
                title="Command menu (Ctrl+K)"
                className="mb-1 flex items-center justify-center rounded-xl border border-[var(--border-subtle)] bg-[var(--bg-secondary)] py-2 text-[var(--text-secondary)] hover:text-[var(--text-primary)]"
              >
                <RiCommandLine size={15} />
              </button>
            )}
            {navItems.filter((i) => i.group === "workspace").map(renderNavButton)}
          </nav>
          <div className="my-2.5 border-t border-[var(--border-subtle)]" />
          {!sidebarCollapsed && <div className="mb-1 px-2 text-[10px] font-semibold uppercase tracking-wider text-[var(--text-muted)]">Configure</div>}
          <nav className="flex flex-col gap-0.5">{navItems.filter((i) => i.group === "configure").map(renderNavButton)}</nav>
        </div>

        <div className={`space-y-2 border-t border-[var(--border-subtle)] p-2.5 ${sidebarCollapsed ? "px-2" : ""}`}>
          {!sidebarCollapsed && (
            <>
              <UsageMeter provider={usage.provider || hostState.approvalMode || "local"} inputTokens={usage.inputTokens} outputTokens={usage.outputTokens} compact />
              <button
                type="button"
                onClick={() => setCommandOpen(true)}
                className="flex w-full items-center justify-between rounded-xl border border-[var(--border-subtle)] bg-[var(--bg-secondary)] px-2.5 py-2 text-xs text-[var(--text-secondary)] hover:bg-[var(--bg-hover)] hover:text-[var(--text-primary)]"
              >
                <span className="inline-flex items-center gap-2">
                  <RiCommandLine size={14} />
                  <span>Command menu</span>
                </span>
                <kbd className="rounded border border-[var(--border-subtle)] px-1.5 py-0.5 font-mono text-[9.5px] text-[var(--text-muted)]">Ctrl K</kbd>
              </button>

              <div className="flex items-center justify-between rounded-xl border border-[var(--border-subtle)] bg-[var(--bg-secondary)] px-2.5 py-2">
                <div className="min-w-0">
                  <div className="text-[9.5px] uppercase tracking-wider text-[var(--text-muted)]">Privacy</div>
                  <div className="mt-0.5 truncate text-[11px] font-medium text-[var(--text-primary)]">
                    {hostState.blackout ? "Blackout · local only" : "Standard"}
                  </div>
                </div>
                <button
                  type="button"
                  onClick={() => applyHostSetting("blackout", !hostState.blackout)}
                  title={hostState.blackout ? "Disable blackout" : "Enable blackout"}
                  className={`relative h-5 w-9 shrink-0 rounded-full transition-colors ${
                    hostState.blackout ? "bg-emerald-500/80" : "bg-white/10"
                  }`}
                >
                  <span
                    className={`absolute top-0.5 h-4 w-4 rounded-full bg-white transition-transform ${
                      hostState.blackout ? "translate-x-[18px]" : "translate-x-0.5"
                    }`}
                  />
                </button>
              </div>

              <button
                type="button"
                onClick={() => postToHost("open_native_settings")}
                className="flex w-full items-center justify-between rounded-xl border border-[var(--border-subtle)] bg-[var(--bg-secondary)] px-2.5 py-2 text-xs text-[var(--text-secondary)] hover:bg-[var(--bg-hover)] hover:text-[var(--text-primary)]"
              >
                <span>Native settings</span>
                <RiExternalLinkLine size={13} />
              </button>
            </>
          )}
          {sidebarCollapsed && (
            <>
              <button
                type="button"
                title={hostState.blackout ? "Blackout ON" : "Blackout OFF"}
                onClick={() => applyHostSetting("blackout", !hostState.blackout)}
                className={`flex w-full items-center justify-center rounded-xl border py-2 ${
                  hostState.blackout ? "border-emerald-500/30 bg-emerald-500/10 text-emerald-300" : "border-[var(--border-subtle)] text-[var(--text-secondary)]"
                }`}
              >
                <RiShieldCheckLine size={15} />
              </button>
              <button
                type="button"
                title="Native settings"
                onClick={() => postToHost("open_native_settings")}
                className="flex w-full items-center justify-center rounded-xl border border-[var(--border-subtle)] py-2 text-[var(--text-secondary)] hover:text-[var(--text-primary)]"
              >
                <RiExternalLinkLine size={15} />
              </button>
            </>
          )}
        </div>
      </aside>

      {/* Main + Viewer */}
      <div className="flex min-w-0 flex-1">
        <main className="flex min-w-0 flex-1 flex-col">
          {/* Header */}
          <header className="flex shrink-0 items-center justify-between gap-3 border-b border-[var(--border-subtle)] bg-[var(--bg-primary)]/75 px-5 py-2.5 backdrop-blur">
            <div className="flex min-w-0 items-center gap-2.5">
              <h1 className="truncate text-sm font-semibold">{meta.title}</h1>
              {thinkingPhase && (
                <ThinkingLoader phases={[thinkingPhase]} done={thinkingDone} size="sm" variant="pill" />
              )}
              {busy && (
                <span className="hidden items-center gap-1 text-[10px] tabular-nums text-[var(--text-muted)] sm:inline-flex">
                  <RiTimeLine size={11} /> {elapsedSeconds}s
                </span>
              )}
              {!hasHost && (
                <span className="rounded-full border border-amber-500/30 bg-amber-500/10 px-2 py-0.5 text-[10px] font-medium text-amber-300">
                  Preview mode
                </span>
              )}
              {listening && (
                <span className="inline-flex items-center gap-1 rounded-full border border-red-500/30 bg-red-500/10 px-2 py-0.5 text-[10px] font-medium text-red-300">
                  <span className="h-1.5 w-1.5 animate-pulse rounded-full bg-red-400" /> Listening
                </span>
              )}
            </div>
            <div className="flex shrink-0 items-center gap-1.5">
              {route !== "chat" && <span className="hidden max-w-[280px] truncate text-[11px] text-[var(--text-muted)] xl:inline">{meta.subtitle}</span>}
              {tokenTotal > 0 && (
                <UsageMeter provider={usage.provider || "model"} inputTokens={usage.inputTokens} outputTokens={usage.outputTokens} compact />
              )}
              <button
                type="button"
                onClick={() => fileInputRef.current?.click()}
                className="inline-flex items-center gap-1.5 rounded-full border border-[var(--border-subtle)] bg-[var(--bg-secondary)] px-2.5 py-1.5 text-[11px] text-[var(--text-secondary)] hover:text-[var(--text-primary)]"
                title="Attach file"
              >
                <RiAttachment2 size={13} />
                <span className="hidden md:inline">Attach</span>
              </button>
              <button
                type="button"
                onClick={() => postToHost("ask_screen")}
                className="inline-flex items-center gap-1.5 rounded-full border border-[var(--border-subtle)] bg-[var(--bg-secondary)] px-2.5 py-1.5 text-[11px] text-[var(--text-secondary)] hover:text-[var(--text-primary)]"
                title="Ask about screen / snip"
              >
                <RiApps2Line size={13} />
                <span className="hidden md:inline">Ask screen</span>
              </button>
              {(viewer || jobDetail || lesson?.url) && (
                <button
                  type="button"
                  onClick={() => setViewerOpen((v) => !v)}
                  className={`inline-flex items-center gap-1.5 rounded-full border px-2.5 py-1.5 text-[11px] ${
                    viewerOpen
                      ? "border-blue-500/40 bg-blue-500/10 text-blue-200"
                      : "border-[var(--border-subtle)] bg-[var(--bg-secondary)] text-[var(--text-secondary)] hover:text-[var(--text-primary)]"
                  }`}
                  title="Toggle viewer pane (Ctrl+Shift+L)"
                >
                  <RiFolderOpenLine size={13} />
                  <span className="hidden lg:inline">Viewer</span>
                </button>
              )}
              <button
                type="button"
                onClick={() => setCommandOpen(true)}
                className="inline-flex items-center gap-1.5 rounded-full border border-[var(--border-subtle)] bg-[var(--bg-secondary)] px-2.5 py-1.5 text-[11px] text-[var(--text-secondary)] hover:text-[var(--text-primary)]"
                title="Command menu (Ctrl+K)"
              >
                <RiCommandLine size={13} />
                <span className="hidden sm:inline">Ctrl K</span>
              </button>
            </div>
          </header>

          {/* Route body */}
          {route === "chat" ? (
            <div className="flex min-h-0 flex-1 flex-col">
              <div className="min-h-0 flex-1 overflow-y-auto px-5 py-5">
                <div className="mx-auto w-full max-w-3xl space-y-4">
                  {approvals.length > 0 && (
                    <div className="space-y-2">
                      {approvals.map((req) => (
                        <ApprovalCard key={req.id} request={req} onRespond={handleApprove} deadline={req.deadline} />
                      ))}
                    </div>
                  )}

                  {decisions.length > 0 && (
                    <DecisionInbox
                      decisions={decisions}
                      onDecide={(d, answer) => {
                        postToHost("decision_reply", { id: d.id, answer });
                        setDecisions((prev) => prev.filter((item) => item.id !== d.id));
                      }}
                    />
                  )}

                  {routeInfo && (
                    <div className="flex flex-wrap items-center gap-2 rounded-xl border border-blue-500/20 bg-blue-500/[0.06] px-3 py-2 text-[11px] text-[var(--text-secondary)]">
                      <span className="inline-flex items-center gap-1.5 rounded-full bg-blue-500/15 px-2 py-0.5 font-semibold text-blue-300">
                        <RiSparkling2Line size={11} />
                        Routed
                      </span>
                      <span className="font-medium text-[var(--text-primary)]">{routeInfo.title || routeInfo.intent}</span>
                      <span className="text-[var(--text-muted)]">→</span>
                      <span>{routeInfo.execution === "job" ? "autonomous job" : routeInfo.execution || "direct answer"}</span>
                      {routeInfo.goal && routeInfo.goal !== routeInfo.title && (
                        <span className="truncate text-[var(--text-muted)]" title={routeInfo.goal}>· {routeInfo.goal}</span>
                      )}
                      {routeInfo.reason && <span className="truncate text-[var(--text-muted)]">· {routeInfo.reason}</span>}
                    </div>
                  )}

                  {planSteps.length > 0 && (
                    <PlanReviewCard
                      key={planSteps.map((s) => s.id).join("|")}
                      steps={planSteps}
                      jobId={planJobId || lastJobId}
                      startedAt={jobStartedAt || undefined}
                      canRetry={Boolean(planJobId || lastJobId)}
                      onApply={(next) => {
                        setPlanSteps(next);
                        postToHost("plan_update", { jobId: planJobId || lastJobId, steps: next.map((s) => s.title) });
                      }}
                      onRetryFromFailed={(next) => {
                        const firstOpen = next.findIndex((s) => !["done", "completed"].includes(s.status));
                        if (firstOpen >= 0) {
                          setPlanSteps(next.map((s, i) => (i >= firstOpen ? { ...s, status: "pending" } : s)));
                        }
                        resumeJob(planJobId || lastJobId);
                      }}
                    />
                  )}

                  {messages.map((m) => (
                    <div key={m.id} className={`flex flex-col ${m.role === "You" ? "items-end" : "items-start"}`}>
                      <div className="mb-1 flex items-center gap-2 text-[11px] font-medium text-[var(--text-muted)]">
                        <span>{m.role}</span>
                        {m.streaming && <span className="text-blue-400">streaming…</span>}
                        {m.jobId && (
                          <button type="button" onClick={() => viewJob(m.jobId!)} className="font-mono text-[10px] text-blue-400 hover:underline">
                            job {m.jobId}
                          </button>
                        )}
                      </div>
                      <div
                        className={`max-w-full rounded-2xl border px-4 py-3 ${
                          m.role === "You"
                            ? "w-auto max-w-[85%] border-blue-500/30 bg-blue-600/15 text-[var(--text-primary)]"
                            : "w-full border-[var(--border-subtle)] bg-[var(--bg-secondary)] text-[var(--text-primary)]"
                        }`}
                      >
                        {m.role === "VoxClick" ? (
                          <Markdown text={m.text} streaming={m.streaming} />
                        ) : (
                          <p className="whitespace-pre-wrap text-sm leading-relaxed">{m.text}</p>
                        )}

                        {m.verification && (
                          <div
                            className={`mt-3 rounded-xl border px-3 py-2 text-[11px] ${
                              m.verification.ok
                                ? "border-emerald-500/25 bg-emerald-500/10 text-emerald-200"
                                : "border-amber-500/25 bg-amber-500/10 text-amber-200"
                            }`}
                          >
                            <div className="flex items-center gap-1.5 font-medium">
                              {m.verification.ok ? <RiCheckLine size={13} /> : <RiAlertLine size={13} />}
                              <span>{m.verification.ok ? "Artifacts verified" : "Verification found issues"}</span>
                              {typeof m.verification.checked?.length === "number" && (
                                <span className="text-[10px] opacity-75">· {m.verification.checked.length} checked</span>
                              )}
                            </div>
                            {!!m.verification.issues?.length && (
                              <ul className="mt-1 list-disc space-y-0.5 pl-4">
                                {m.verification.issues.slice(0, 5).map((issue, idx) => (
                                  <li key={idx}>{issue}</li>
                                ))}
                              </ul>
                            )}
                          </div>
                        )}

                        {m.waiting && (
                          <div className="mt-3 rounded-xl border border-amber-500/30 bg-amber-500/10 p-3 text-xs text-amber-200">
                            <div className="font-semibold">Waiting for you</div>
                            <div className="mt-1 whitespace-pre-wrap">{m.waiting.step || m.waiting.reason || m.waiting.url || "Complete the manual step, then resume."}</div>
                            {m.jobId && (
                              <button
                                type="button"
                                onClick={() => resumeJob(m.jobId)}
                                className="mt-2 inline-flex items-center gap-1.5 rounded-lg bg-amber-500/20 px-2.5 py-1 text-[11px] font-medium text-amber-100 hover:bg-amber-500/30"
                              >
                                <RiPlayLine size={12} /> Resume job
                              </button>
                            )}
                          </div>
                        )}

                        {m.artifacts && m.artifacts.length > 0 && (
                          <div className="mt-3">
                            <div className="mb-1.5 text-[10px] font-semibold uppercase tracking-wider text-[var(--text-muted)]">Artifacts</div>
                            <div className="flex flex-wrap gap-2">
                              {m.artifacts.map((art) => (
                                <ArtifactChip key={art} path={art} onOpen={(p) => openArtifactView(p)} />
                              ))}
                            </div>
                          </div>
                        )}

                        {m.sources && m.sources.length > 0 && (
                          <div className="mt-3 flex flex-wrap items-center gap-1.5">
                            <span className="text-[10px] font-semibold uppercase tracking-wider text-[var(--text-muted)]">Sources</span>
                            {m.sources.map((src, idx) => (
                              <button
                                key={`${src.url}-${idx}`}
                                type="button"
                                title={src.snippet || src.url}
                                onClick={() => src.url && openExternal(src.url)}
                                className="inline-flex max-w-[220px] items-center gap-1 rounded-full border border-[var(--border-subtle)] bg-[var(--bg-primary)] px-2.5 py-1 text-[10.5px] text-[var(--text-secondary)] hover:border-[var(--border-strong)] hover:text-[var(--text-primary)]"
                              >
                                <span className="truncate">{src.title}</span>
                                <RiExternalLinkLine size={10} className="shrink-0 opacity-70" />
                              </button>
                            ))}
                          </div>
                        )}

                        {typeof m.costUsd === "number" && m.costUsd > 0 && (
                          <div className="mt-2 font-mono text-[10px] text-[var(--text-muted)]">cost est. ${m.costUsd.toFixed(4)}</div>
                        )}

                        {m.nextActions && m.nextActions.length > 0 && (
                          <div className="mt-3 flex flex-wrap gap-1.5">
                            {m.nextActions.map((act) => (
                              <button
                                key={act}
                                type="button"
                                onClick={() => sendPrompt(act)}
                                className="rounded-full border border-[var(--border-subtle)] bg-[var(--bg-primary)] px-3 py-1 text-xs text-[var(--text-secondary)] hover:border-[var(--border-strong)] hover:text-[var(--text-primary)]"
                              >
                                {act}
                              </button>
                            ))}
                          </div>
                        )}
                      </div>
                    </div>
                  ))}

                  {chatTools.length > 0 && (
                    <ToolCallGroup defaultOpen label={`Used ${chatTools.length} tool${chatTools.length === 1 ? "" : "s"}`} runningLabel={anyRunningTools ? "Using tools…" : undefined}>
                      {chatTools.map((t) => (
                        <ToolCallCard
                          key={t.id}
                          name={t.name}
                          summary={t.summary}
                          status={t.status}
                          args={t.args}
                          result={t.result}
                          error={t.error}
                          duration={t.duration}
                          startedAt={t.startedAt}
                        />
                      ))}
                    </ToolCallGroup>
                  )}

                  {subagents.length > 0 && (
                    <div className="rounded-2xl border border-[var(--border-subtle)] bg-[var(--bg-secondary)] p-3.5">
                      <div className="mb-2 flex items-center justify-between">
                        <span className="text-xs font-semibold text-[var(--text-primary)]">Subagent workers</span>
                        <span className="text-[10px] text-[var(--text-muted)]">{subagents.length} worker(s)</span>
                      </div>
                      <div className="grid gap-2 sm:grid-cols-2">
                        {subagents.map((sa) => (
                          <div key={sa.id} className="rounded-xl border border-[var(--border-subtle)] bg-[var(--bg-primary)] p-2.5">
                            <div className="flex items-center justify-between gap-2">
                              <span className="truncate text-[11px] font-medium text-[var(--text-primary)]">{sa.label || sa.id}</span>
                              <span className="shrink-0 rounded-full bg-white/5 px-2 py-0.5 text-[9.5px] font-semibold uppercase text-[var(--text-secondary)]">
                                {sa.status || "working"}
                              </span>
                            </div>
                            {typeof sa.progress === "number" && (
                              <div className="mt-1.5 h-1 overflow-hidden rounded-full bg-white/10">
                                <div className="h-full rounded-full bg-blue-500" style={{ width: `${Math.min(100, Math.max(0, sa.progress))}%` }} />
                              </div>
                            )}
                            {(sa.summary || sa.result) && (
                              <div className="mt-1.5 line-clamp-3 text-[10.5px] text-[var(--text-secondary)]">{sa.summary || sa.result}</div>
                            )}
                          </div>
                        ))}
                      </div>
                    </div>
                  )}

                  {verification && !messages.some((m) => m.verification) && (
                    <div
                      className={`rounded-xl border px-3 py-2 text-[11px] ${
                        verification.ok
                          ? "border-emerald-500/25 bg-emerald-500/10 text-emerald-200"
                          : "border-amber-500/25 bg-amber-500/10 text-amber-200"
                      }`}
                    >
                      <span className="font-medium">{verification.ok ? "Verification passed" : "Verification failed"}</span>
                      {verification.summary && <span className="ml-2 opacity-85">{verification.summary}</span>}
                      {verification.attempt ? <span className="ml-2 opacity-70">attempt {verification.attempt + 1}</span> : null}
                    </div>
                  )}

                  {busy && (
                    <div className="flex items-center gap-2 text-[11px] text-[var(--text-muted)]">
                      <ThinkingLoader phases={[thinkingPhase || "Working…"]} done={false} size="sm" variant="plain" />
                      <span className="tabular-nums">{elapsedSeconds}s</span>
                      <button type="button" onClick={stopActive} className="rounded-full border border-[var(--border-subtle)] px-2 py-0.5 text-[10px] hover:text-red-300">
                        Stop
                      </button>
                    </div>
                  )}

                  {liveArtifacts.length > 0 && (
                    <div className="space-y-1.5">
                      <div className="text-[11px] font-medium text-[var(--text-muted)]">Artifacts being created</div>
                      <div className="flex flex-wrap gap-2">
                        {liveArtifacts.map((art) => (
                          <ArtifactChip
                            key={art.path}
                            path={art.path}
                            kind={art.kind}
                            title={art.title}
                            onOpen={(p) => openArtifactView(p, art.title)}
                          />
                        ))}
                      </div>
                    </div>
                  )}

                  <div ref={streamEndRef} />
                </div>
              </div>

              {/* Composer */}
              <div className="shrink-0 border-t border-[var(--border-subtle)] bg-[var(--bg-primary)] px-5 py-3.5">
                <div className="mx-auto w-full max-w-3xl">
                  {queuedPrompts.length > 0 && (
                    <div className="mb-2 flex flex-wrap items-center gap-1.5">
                      <span className="text-[10px] font-semibold uppercase tracking-wider text-[var(--text-muted)]">Queued ({queuedPrompts.length})</span>
                      {queuedPrompts.map((q, idx) => (
                        <span key={`${q}-${idx}`} className="inline-flex max-w-[240px] items-center gap-1 rounded-full border border-[var(--border-subtle)] bg-[var(--bg-secondary)] px-2.5 py-1 text-[10.5px] text-[var(--text-secondary)]">
                          <span className="truncate">{q}</span>
                          <button
                            type="button"
                            title="Remove from queue"
                            onClick={() => setQueuedPrompts((prev) => prev.filter((_, i) => i !== idx))}
                            className="text-[var(--text-muted)] hover:text-red-300"
                          >
                            <RiCloseLine size={11} />
                          </button>
                        </span>
                      ))}
                      <button type="button" onClick={() => setQueuedPrompts([])} className="text-[10px] text-[var(--text-muted)] hover:text-red-300">
                        Clear
                      </button>
                    </div>
                  )}

                  {attachments.length > 0 && (
                    <div className="mb-2 flex flex-wrap gap-1.5">
                      {attachments.map((att) => (
                        <span key={att.path} className="inline-flex max-w-[240px] items-center gap-1.5 rounded-full border border-[var(--border-subtle)] bg-[var(--bg-secondary)] px-2.5 py-1 text-[11px] text-[var(--text-primary)]" title={att.path}>
                          <RiAttachment2 size={12} className="shrink-0 text-blue-400" />
                          <span className="truncate">{att.name}</span>
                          <button
                            type="button"
                            title="Remove attachment"
                            onClick={() => {
                              postToHost("attach_remove", { name: att.name });
                              setAttachments((prev) => prev.filter((a) => a.path !== att.path));
                            }}
                            className="text-[var(--text-muted)] hover:text-red-300"
                          >
                            <RiCloseLine size={12} />
                          </button>
                        </span>
                      ))}
                    </div>
                  )}

                  {showSlash && !busy && (
                    <div className="mb-2 flex flex-wrap gap-1.5">
                      {SLASH_COMMANDS.map((s) => (
                        <button
                          key={s.cmd}
                          type="button"
                          title={s.label}
                          onClick={() => setPrompt(s.cmd)}
                          className="inline-flex items-center gap-1.5 rounded-full border border-[var(--border-subtle)] bg-[var(--bg-secondary)] px-3 py-1 text-xs text-[var(--text-secondary)] hover:text-[var(--text-primary)]"
                        >
                          <RiTerminalBoxLine size={12} className="text-blue-400" />
                          <span className="font-mono">{s.cmd.trim()}</span>
                        </button>
                      ))}
                    </div>
                  )}

                  <div className="rounded-2xl border border-[var(--border-subtle)] bg-[var(--bg-secondary)] p-3 focus-within:border-[var(--border-strong)]">
                    <textarea
                      ref={composerRef}
                      value={prompt}
                      onChange={(e) => setPrompt(e.target.value)}
                      onKeyDown={(e) => {
                        if (e.key === "Enter" && !e.shiftKey) {
                          e.preventDefault();
                          sendPrompt();
                        }
                      }}
                      placeholder={busy ? "Queue or steer the running job…" : "Ask VoxClick anything, drop a file, or type / for commands…"}
                      rows={2}
                      className="w-full resize-none bg-transparent text-sm text-[var(--text-primary)] outline-none placeholder:text-[var(--text-muted)]"
                    />
                    <div className="mt-2 flex flex-wrap items-center justify-between gap-2 border-t border-[var(--border-subtle)] pt-2">
                      <div className="flex items-center gap-1.5">
                        <SegmentedControl
                          options={[
                            { value: "Command", label: "Command" },
                            { value: "Dictate", label: "Dictate" },
                            { value: "Job", label: "Job" },
                          ]}
                          value={mode}
                          onChange={(v) => setMode(v as "Command" | "Dictate" | "Job")}
                          size="sm"
                        />
                        <button
                          type="button"
                          title="Attach file"
                          onClick={() => fileInputRef.current?.click()}
                          className="flex h-7 w-7 items-center justify-center rounded-lg border border-[var(--border-subtle)] bg-[var(--bg-primary)] text-[var(--text-secondary)] hover:text-[var(--text-primary)]"
                        >
                          <RiAttachment2 size={14} />
                        </button>
                        <button
                          type="button"
                          title={hostState.voiceOn ? "Mute spoken replies" : "Unmute spoken replies"}
                          onClick={() => applyHostSetting("voiceOn", !hostState.voiceOn)}
                          className={`flex h-7 w-7 items-center justify-center rounded-lg border ${
                            hostState.voiceOn
                              ? "border-blue-500/40 bg-blue-500/10 text-blue-300"
                              : "border-[var(--border-subtle)] bg-[var(--bg-primary)] text-[var(--text-muted)]"
                          }`}
                        >
                          <RiMicLine size={14} />
                        </button>
                      </div>
                      <div className="flex items-center gap-1.5">
                        <span className="hidden text-[10px] text-[var(--text-muted)] md:inline">
                          {tokenTotal > 0 ? `${tokenTotal.toLocaleString()} tokens` : "Ctrl+K commands"}
                        </span>
                        {busy ? (
                          <>
                            {activeJobId && (
                              <button
                                type="button"
                                onClick={steerActive}
                                disabled={!prompt.trim()}
                                title="Send this note to the running job on its next step"
                                className="inline-flex h-8 items-center gap-1 rounded-xl border border-blue-500/40 bg-blue-500/10 px-2.5 text-xs font-medium text-blue-200 hover:bg-blue-500/20 disabled:opacity-40"
                              >
                                <RiArrowRightLine size={13} /> Steer
                              </button>
                            )}
                            <button
                              type="button"
                              onClick={() => sendPrompt()}
                              disabled={!prompt.trim()}
                              title="Queue this prompt to run next"
                              className="inline-flex h-8 items-center gap-1 rounded-xl border border-[var(--border-subtle)] bg-[var(--bg-primary)] px-2.5 text-xs font-medium text-[var(--text-secondary)] hover:text-[var(--text-primary)] disabled:opacity-40"
                            >
                              <RiAddLine size={13} /> Queue
                            </button>
                            <button
                              type="button"
                              onClick={stopActive}
                              className="inline-flex h-8 items-center gap-1 rounded-xl border border-red-500/40 bg-red-500/10 px-2.5 text-xs font-semibold text-red-300 hover:bg-red-500/20"
                            >
                              <RiStopCircleLine size={13} /> Stop
                            </button>
                          </>
                        ) : (
                          <button
                            type="button"
                            onClick={() => sendPrompt()}
                            disabled={!prompt.trim()}
                            className="flex h-8 items-center gap-1.5 rounded-xl bg-blue-600 px-3.5 text-xs font-semibold text-white hover:bg-blue-500 disabled:opacity-40"
                          >
                            <span>Send</span>
                            <RiSendPlane2Fill size={13} />
                          </button>
                        )}
                      </div>
                    </div>
                  </div>
                  {lastPrompt && !busy && (
                    <div className="mt-1.5 flex items-center justify-between px-1 text-[10px] text-[var(--text-muted)]">
                      <span className="truncate">Last request: {lastPrompt}</span>
                      <button
                        type="button"
                        onClick={() => {
                          setPrompt(lastPrompt);
                          window.setTimeout(() => composerRef.current?.focus(), 20);
                        }}
                        className="ml-2 shrink-0 text-blue-400 hover:underline"
                      >
                        Edit & retry
                      </button>
                    </div>
                  )}
                </div>
              </div>
            </div>
          ) : (
            <div className="min-h-0 flex-1 overflow-y-auto p-5">
              <div className="mx-auto w-full max-w-5xl" data-screen>
                {route === "onboarding" && !hasHost && (
                  <div className="mb-3 rounded-xl border border-amber-500/25 bg-amber-500/10 p-3 text-xs text-amber-200">
                    Preview mode: saving settings and finishing onboarding requires the Windows desktop host.
                  </div>
                )}
                <ScreenView {...screenProps} />
              </div>
            </div>
          )}
        </main>

        {/* Right Viewer Pane */}
        {viewerOpen && (
          <>
            <div
              role="separator"
              aria-orientation="vertical"
              onMouseDown={startResize}
              className="w-1 shrink-0 cursor-col-resize bg-transparent transition-colors hover:bg-blue-500/40"
              title="Drag to resize viewer"
            />
            <div style={{ width: viewerWidth }} className="h-full min-h-0 shrink-0">
              <ViewerPane
                activeTab={viewerTab}
                onTabChange={setViewerTab}
                viewer={viewer}
                jobDetail={jobDetail}
                lesson={lesson}
                onOpenArtifact={openArtifactView}
                onOpenExternal={openExternal}
                onReveal={(path) => postToHost("reveal_artifact", { path })}
                onPrint={(path) => postToHost("print_artifact", { path })}
                onJobAction={jobAction}
                onLessonControl={lessonControl}
                onClosePane={() => setViewerOpen(false)}
              />
            </div>
          </>
        )}
      </div>

      <input
        ref={fileInputRef}
        type="file"
        multiple
        className="hidden"
        onChange={(e) => {
          handleFiles(e.target.files);
          e.target.value = "";
        }}
      />

      <CommandMenu
        open={commandOpen}
        onOpenChange={setCommandOpen}
        commands={commands}
        placeholder="Jump to a screen, start a job, toggle privacy…"
      />
      <ToastStack toasts={toasts} onDismiss={dismissToast} />
    </div>
  );
}

/* ------------------------------ Plan Review Card ------------------------------ */

function PlanReviewCard({
  steps,
  jobId,
  startedAt,
  canRetry,
  onApply,
  onRetryFromFailed,
}: {
  steps: PlanStep[];
  jobId?: string;
  startedAt?: number;
  canRetry: boolean;
  onApply: (steps: PlanStep[]) => void;
  onRetryFromFailed: (steps: PlanStep[]) => void;
}) {
  const [items, setItems] = useState<PlanStep[]>(steps);
  const [newStep, setNewStep] = useState("");
  const [editing, setEditing] = useState(false);
  const [elapsed, setElapsed] = useState(0);

  useEffect(() => {
    setItems(steps);
  }, [steps]);

  const hasRunning = items.some((s) => ["active", "running"].includes(s.status));
  useEffect(() => {
    if (!startedAt || !hasRunning) return;
    const update = () => setElapsed(Math.max(0, Math.floor((Date.now() - startedAt) / 1000)));
    update();
    const timer = window.setInterval(update, 1000);
    return () => window.clearInterval(timer);
  }, [startedAt, hasRunning]);

  const doneCount = items.filter((s) => ["done", "completed"].includes(s.status)).length;
  const failed = items.some((s) => ["failed", "error", "cancelled"].includes(s.status));
  const pct = items.length ? Math.round((doneCount / items.length) * 100) : 0;
  const dirty = JSON.stringify(items) !== JSON.stringify(steps);

  const move = (index: number, dir: -1 | 1) => {
    const target = index + dir;
    if (target < 0 || target >= items.length) return;
    const copy = [...items];
    [copy[index], copy[target]] = [copy[target], copy[index]];
    setItems(copy);
    setEditing(true);
  };
  const remove = (id: string) => {
    setItems((prev) => prev.filter((s) => s.id !== id));
    setEditing(true);
  };
  const add = () => {
    const title = newStep.trim();
    if (!title) return;
    setItems((prev) => [...prev, { id: `step-${Date.now()}`, title, status: "pending" }]);
    setNewStep("");
    setEditing(true);
  };

  return (
    <div className="rounded-2xl border border-[var(--border-subtle)] bg-[var(--bg-secondary)] p-3.5">
      <div className="flex flex-wrap items-center justify-between gap-2">
        <div className="flex min-w-0 items-center gap-2">
          <span className="text-xs font-semibold text-[var(--text-primary)]">Plan Review</span>
          <span className="rounded-full bg-[var(--bg-hover)] px-2 py-0.5 text-[10px] text-[var(--text-secondary)]">
            {doneCount}/{items.length} done
          </span>
          {jobId && <span className="truncate font-mono text-[10px] text-[var(--text-muted)]">{jobId}</span>}
        </div>
        <div className="flex items-center gap-1.5">
          {startedAt && hasRunning && (
            <span className="inline-flex items-center gap-1 text-[10px] tabular-nums text-[var(--text-muted)]">
              <RiTimeLine size={11} /> {String(Math.floor(elapsed / 60)).padStart(2, "0")}:{String(elapsed % 60).padStart(2, "0")}
            </span>
          )}
          <button
            type="button"
            onClick={() => setEditing((v) => !v)}
            className="rounded-lg border border-[var(--border-subtle)] px-2 py-1 text-[10.5px] text-[var(--text-secondary)] hover:bg-[var(--bg-hover)]"
          >
            {editing ? "Done editing" : "Edit steps"}
          </button>
          {failed && canRetry && (
            <button
              type="button"
              onClick={() => onRetryFromFailed(items)}
              className="inline-flex items-center gap-1 rounded-lg border border-amber-500/35 bg-amber-500/10 px-2 py-1 text-[10.5px] font-medium text-amber-200 hover:bg-amber-500/20"
            >
              <RiPlayLine size={11} /> Retry from failed step
            </button>
          )}
        </div>
      </div>

      <div className="mt-2.5 h-1 overflow-hidden rounded-full bg-white/10">
        <div
          className={`h-full rounded-full transition-all duration-500 ${failed ? "bg-amber-500" : "bg-gradient-to-r from-blue-500 to-cyan-400"}`}
          style={{ width: `${pct}%` }}
        />
      </div>

      <ol className="mt-2.5 space-y-1.5">
        {items.map((step, idx) => {
          const done = ["done", "completed"].includes(step.status);
          const active = ["active", "running"].includes(step.status);
          const isFailed = ["failed", "error", "cancelled"].includes(step.status);
          return (
            <li key={step.id} className="flex items-start gap-2 text-xs">
              <span className="mt-0.5 flex h-4 w-4 shrink-0 items-center justify-center">
                {done ? (
                  <RiCheckLine size={13} className="text-emerald-400" />
                ) : isFailed ? (
                  <RiAlertLine size={13} className="text-red-400" />
                ) : active ? (
                  <span className="h-2 w-2 animate-pulse rounded-full bg-blue-400" />
                ) : (
                  <span className="h-1.5 w-1.5 rounded-full bg-zinc-500" />
                )}
              </span>
              <div className="min-w-0 flex-1">
                {editing ? (
                  <input
                    value={step.title}
                    onChange={(e) => {
                      const value = e.target.value;
                      setItems((prev) => prev.map((s, i) => (i === idx ? { ...s, title: value } : s)));
                    }}
                    className="w-full rounded-lg border border-[var(--border-subtle)] bg-[var(--bg-primary)] px-2 py-1 text-[11.5px] text-[var(--text-primary)] outline-none focus:border-blue-500/60"
                  />
                ) : (
                  <span className={`${done ? "text-[var(--text-secondary)] line-through decoration-white/20" : "text-[var(--text-primary)]"}`}>
                    {idx + 1}. {step.title}
                  </span>
                )}
              </div>
              {editing && (
                <div className="flex shrink-0 items-center gap-1">
                  <button type="button" onClick={() => move(idx, -1)} disabled={idx === 0} title="Move up" className="rounded border border-[var(--border-subtle)] px-1.5 py-0.5 text-[10px] text-[var(--text-secondary)] disabled:opacity-30">
                    ↑
                  </button>
                  <button type="button" onClick={() => move(idx, 1)} disabled={idx === items.length - 1} title="Move down" className="rounded border border-[var(--border-subtle)] px-1.5 py-0.5 text-[10px] text-[var(--text-secondary)] disabled:opacity-30">
                    ↓
                  </button>
                  <button type="button" onClick={() => remove(step.id)} title="Remove step" className="rounded border border-[var(--border-subtle)] px-1.5 py-0.5 text-[var(--text-secondary)] hover:text-red-300">
                    <RiCloseLine size={11} />
                  </button>
                </div>
              )}
            </li>
          );
        })}
      </ol>

      {editing && (
        <div className="mt-2.5 flex flex-wrap items-center gap-1.5">
          <input
            value={newStep}
            onChange={(e) => setNewStep(e.target.value)}
            onKeyDown={(e) => {
              if (e.key === "Enter") {
                e.preventDefault();
                add();
              }
            }}
            placeholder="Add a step…"
            className="min-w-[160px] flex-1 rounded-lg border border-[var(--border-subtle)] bg-[var(--bg-primary)] px-2.5 py-1.5 text-[11px] text-[var(--text-primary)] outline-none focus:border-blue-500/60"
          />
          <button type="button" onClick={add} className="inline-flex items-center gap-1 rounded-lg border border-[var(--border-subtle)] px-2.5 py-1.5 text-[11px] text-[var(--text-secondary)] hover:bg-[var(--bg-hover)]">
            <RiAddLine size={12} /> Add
          </button>
          <button
            type="button"
            disabled={!dirty}
            onClick={() => {
              onApply(items);
              setEditing(false);
            }}
            className="inline-flex items-center gap-1 rounded-lg bg-blue-600 px-2.5 py-1.5 text-[11px] font-medium text-white hover:bg-blue-500 disabled:opacity-40"
          >
            <RiCheckLine size={12} /> Apply plan
          </button>
        </div>
      )}
    </div>
  );
}
