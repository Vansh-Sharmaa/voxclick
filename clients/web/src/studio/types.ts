import type { ApprovalRequest } from "@/components/affectui/approval-card-clean";
import type { ToolCallStatus } from "@/components/affectui/tool-call-card-clean";

export type RouteKey =
  | "chat"
  | "inbox"
  | "runs"
  | "artifacts"
  | "skills"
  | "schedules"
  | "memory"
  | "permissions"
  | "models"
  | "integrations"
  | "settings"
  | "onboarding";

export type PlanStep = { id: string; title: string; status: string };

export type ArtifactRef = { path: string; kind?: string; title?: string };

export type ChatMessage = {
  id: string;
  role: "You" | "VoxClick";
  text: string;
  artifacts?: string[];
  nextActions?: string[];
  streaming?: boolean;
  jobId?: string;
  status?: string;
  waiting?: { step?: string; page?: string; url?: string; reason?: string } | null;
  workspace?: string;
  report?: string;
  verification?: { ok?: boolean; checked?: Array<Record<string, unknown>>; issues?: string[] } | null;
  costUsd?: number | null;
  sources?: { title: string; url?: string; snippet?: string }[];
};

export type ToolItem = {
  id: string;
  name: string;
  summary?: string;
  status: ToolCallStatus;
  args?: unknown;
  result?: unknown;
  error?: string;
  duration?: number;
  startedAt: number;
};

export type RouteInfo = {
  intent: string;
  execution: string;
  title?: string;
  goal?: string;
  reason?: string;
};

export type PendingApproval = ApprovalRequest & { countdown?: number; deadline?: number };

export type Routine = {
  id: string;
  text?: string;
  instruction?: string;
  repeat?: string;
  due_at?: number;
  next_run?: string;
  last_run?: string;
  last_run_at?: number;
  last_result?: string;
  last_status?: string;
  last_error?: string;
  paused?: boolean;
  done?: boolean;
  paused_until?: string;
  kind?: string;
  [key: string]: unknown;
};

export type SkillInstalled = {
  name: string;
  description?: string;
  steps?: unknown[];
  source_url?: string;
  installed_at?: string;
  body?: string;
};

export type WorkflowSkill = { name: string; body?: string };

export type SkillsPayload = {
  workflows?: WorkflowSkill[];
  shortcuts?: Array<Record<string, unknown>>;
  installed?: SkillInstalled[];
  learn_skills_auto?: boolean;
};

export type MemoryFact = {
  id: string;
  content?: string;
  text?: string;
  source?: string;
  category?: string;
  confidence?: number;
  status?: string;
  fact_key?: string;
  created_at?: string;
  updated_at?: string;
  [key: string]: unknown;
};

export type MemoryPayload = { facts?: MemoryFact[] };

export type LessonItem = { content: string; confidence?: number; [key: string]: unknown };

export type ApprovalScope = {
  id: string;
  key?: string;
  label?: string;
  created_at?: string;
  [key: string]: unknown;
};

export type ConnectionServer = {
  name: string;
  transport?: string;
  command?: string;
  args?: string[];
  url?: string;
  token_env?: string;
  enabled?: boolean;
  allowed_tools?: string[];
  mutating_tools?: string[];
  discovered_tools?: string[];
  timeout_s?: number;
  [key: string]: unknown;
};

export type EnabledTool = {
  server: string;
  tool: string;
  namespaced: string;
  description?: string;
  mutating?: boolean;
};

export type ConnectionsPayload = {
  servers?: ConnectionServer[];
  enabled_tools?: EnabledTool[];
};

export type UsageBucket = {
  turns?: number;
  input_tokens?: number;
  output_tokens?: number;
  total_tokens?: number;
  cost_usd?: number;
  cost_display?: string;
};

export type UsagePayload = {
  total?: UsageBucket;
  session?: UsageBucket;
  by_provider?: Record<string, UsageBucket>;
};

export type TurnRow = {
  task_id?: string;
  phase?: string;
  heard?: string;
  route?: string;
  status?: string;
  tools?: string[] | number;
  ms?: number;
  error?: string;
  ts?: string;
  [key: string]: unknown;
};

export type LocalRunStep = {
  text?: string;
  status?: string;
  app?: string;
  via?: string;
  durationMs?: number | null;
  error?: string;
};

export type LocalRun = {
  runId: string;
  task?: string;
  mode?: string;
  state?: string;
  started?: string;
  ended?: string;
  summary?: string;
  stepCount?: number;
  steps?: LocalRunStep[];
};

export type RunsPayload = { turns?: TurnRow[]; local?: LocalRun[] };

export type ActivityRow = {
  kind?: string;
  status?: string;
  summary?: string;
  error?: string;
  ts?: string;
  [key: string]: unknown;
};

export type PrivacyReport = {
  memory?: { active_count?: number; facts?: Array<{ id: string; text: string; source?: string }>; proposals_count?: number; quarantine_count?: number };
  blackout?: boolean;
  routines?: { total?: number; due?: number; paused?: number; failed?: number };
  skills?: { workflows?: number; shortcuts?: number; installed?: number };
  mcp_servers?: Array<{ name: string; transport?: string; enabled?: boolean; tool_count?: number }>;
  usage?: UsageBucket;
  approvals_count?: number;
  destinations?: Record<string, unknown>;
  local_paths?: Array<{ name?: string; path?: string; exists?: boolean; bytes?: number }>;
  [key: string]: unknown;
};

export type ViewerPayload = {
  path?: string;
  title?: string;
  kind?: string;
  error?: string;
  text?: string;
  language?: string;
  dataUrl?: string;
  mime?: string;
  payload?: unknown;
};

export type LessonState = {
  url?: string;
  title?: string;
  mode?: string;
  active?: boolean;
  action?: string;
  say?: string;
};

export type JobEventRow = Record<string, unknown> & { type?: string; ts?: string; summary?: string; text?: string; status?: string };
export type JobStepRow = Record<string, unknown> & { step?: number; label?: string; status?: string; ts?: string };

export type JobDetailPayload = {
  id?: string;
  path?: string;
  status?: string;
  objective?: string;
  events?: JobEventRow[];
  steps?: JobStepRow[];
  waiting?: Record<string, unknown> | null;
  report?: string;
  [key: string]: unknown;
};

export type DataMap = Record<string, { loading?: boolean; ok?: boolean; payload?: unknown; error?: string }>;

export type UiPrefs = {
  theme: "dark" | "light" | "system";
  highContrast: boolean;
  reducedMotion: boolean;
  density: "comfortable" | "compact";
  accent: "blue" | "violet" | "emerald" | "amber";
};

export type ActionFeedback = {
  ok?: boolean;
  action?: string;
  message?: string;
  detail?: string;
  payload?: unknown;
  at: number;
};

export type SettingKey =
  | "blackout"
  | "voiceOn"
  | "voiceStyle"
  | "cuesOn"
  | "autoCollapse"
  | "liteMode"
  | "learnSkillsAuto"
  | "approvalMode"
  | "fastModel"
  | "fallbackProviders"
  | "offlineProvider"
  | "userName"
  | "launchAtLogin"
  | "systemVolume"
  | "systemMuted";
