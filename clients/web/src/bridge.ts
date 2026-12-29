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
  | { type: "continuity"; text: string };

export type StudioJobItem = {
  id: string;
  title: string;
  status: string;
  updatedAt: string;
  reportPath?: string;
  folderPath?: string;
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
