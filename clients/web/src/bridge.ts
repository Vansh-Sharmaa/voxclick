export type StudioHostEvent =
  | { type: "state"; payload: Partial<StudioHostState> }
  | { type: "message"; role: "You" | "VoxClick"; text: string; id?: string }
  | { type: "phase"; phase: string; done?: boolean }
  | {
      type: "tool";
      id: string;
      name: string;
      summary?: string;
      status: "running" | "success" | "error";
      args?: unknown;
      result?: unknown;
      error?: string;
      duration?: number;
    }
  | {
      type: "result";
      answer: string;
      artifacts: string[];
      nextActions: string[];
      status?: string;
      waiting?: { step?: string; page?: string; url?: string; reason?: string } | null;
      job_id?: string;
      title?: string;
      workspace?: string;
      report?: string;
      verification?: {
        ok?: boolean;
        checked?: Array<Record<string, unknown>>;
        issues?: string[];
      } | null;
      cost_usd?: number | null;
    }
  | {
      type: "decision";
      id: string;
      title: string;
      detail?: string;
      primary: string;
      secondary: string;
    }
  | { type: "briefing"; text: string }
  | { type: "continuity"; text: string }
  | { type: "token"; id?: string; delta: string }
  | {
      type: "route";
      intent: string;
      execution: string;
      title?: string;
      goal?: string;
      source?: string;
      reason?: string;
    }
  | {
      type: "plan";
      jobId?: string;
      steps: { id: string; title: string; status: string }[];
    }
  | { type: "plan_updated"; ok?: boolean; steps?: string[] }
  | {
      type: "job";
      id: string;
      title: string;
      status: string;
      step?: number;
      workspace?: string;
      report?: string;
      artifacts?: string[];
      error?: string;
    }
  | { type: "artifact"; path: string; kind?: string; title?: string }
  | {
      type: "approval";
      id?: string;
      title?: string;
      tool?: string;
      detail?: string;
      risk?: string;
      countdown?: number;
    }
  | { type: "model"; provider: string; input_tokens?: number; output_tokens?: number }
  | {
      type: "verification";
      ok?: boolean;
      attempt?: number;
      issues?: string[];
      checked?: number;
      summary?: string;
    }
  | {
      type: "subagent";
      id?: string;
      action?: string;
      label?: string;
      status?: string;
      progress?: number;
      summary?: string;
      result?: string;
      tasks?: unknown[];
      steps?: unknown[];
      merged?: unknown;
      [key: string]: unknown;
    }
  | { type: "viewer"; path?: string; title?: string; kind?: string; [key: string]: unknown }
  | { type: "job_detail"; id?: string; ok?: boolean; payload?: unknown; error?: string }
  | { type: "data"; key: string; ok?: boolean; payload?: unknown; error?: string }
  | { type: "action_result"; ok?: boolean; action?: string; message?: string; detail?: string; payload?: unknown }
  | {
      type: "lesson";
      url?: string;
      title?: string;
      mode?: string;
      action?: string;
      say?: string;
      active?: boolean;
    }
  | { type: "attachment"; name?: string; path?: string }
  | { type: "listening"; active?: boolean; level?: number }
  | { type: "peek"; kind?: string; title?: string; detail?: string; artifact?: string }
  | { type: "approval_resolved"; id: string; decision?: string }
  | { type: "error"; id?: string; message?: string; error?: string }
  | { type: "done"; job_id?: string; status?: string };

export type StudioJobItem = {
  id: string;
  title: string;
  status: string;
  updatedAt: string;
  reportPath?: string;
  folderPath?: string;
  step?: number;
  totalSteps?: number;
  waiting?: boolean;
  waitingStep?: string;
  routine?: boolean;
};

export type StudioHostState = {
  blackout: boolean;
  voiceOn: boolean;
  voiceStyle: string;
  captureMode: string;
  smartRouter: boolean;
  coreMode: string;
  activeApp: string;
  jobs: StudioJobItem[];
  cuesOn?: boolean;
  autoCollapse?: boolean;
  liteMode?: boolean;
  learnSkillsAuto?: boolean;
  approvalMode?: string;
  fastModel?: string;
  fallbackProviders?: string;
  offlineProvider?: string;
  onboarded?: boolean;
  userName?: string;
  brainUrl?: string;
};

declare global {
  interface Window {
    chrome?: {
      webview?: {
        postMessage: (message: unknown) => void;
      };
    };
    __voxclickDispatch?: (event: StudioHostEvent) => void;
  }
}

export function postToHost(action: string, data: Record<string, unknown> = {}): boolean {
  try {
    const wv = window.chrome?.webview;
    if (wv && typeof wv.postMessage === "function") {
      wv.postMessage({ action, ...data });
      return true;
    }
  } catch {
    // Ignore when running outside WebView2.
  }
  return false;
}
