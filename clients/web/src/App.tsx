import { useEffect, useMemo, useRef, useState } from "react";
import {
  RiApps2Line,
  RiAttachment2,
  RiBookOpenLine,
  RiBriefcase4Line,
  RiChat3Line,
  RiCheckLine,
  RiExternalLinkLine,
  RiMicLine,
  RiRefreshLine,
  RiSendPlane2Fill,
  RiSettings3Line,
  RiShieldCheckLine,
  RiSparkling2Line,
  RiTerminalBoxLine,
} from "@remixicon/react";
import { ThinkingLoader } from "@/components/affectui/thinking-loader-clean";
import { ToolCallCard, type ToolCallStatus } from "@/components/affectui/tool-call-card-clean";
import { DecisionInbox, type Decision } from "@/components/affectui/decision-inbox-clean";
import { ProgressTracker, type ProgressStep } from "@/components/affectui/progress-tracker-clean";
import { ChangeSummary } from "@/components/affectui/change-summary-clean";
import { SmartRecommendation, type Recommendation } from "@/components/affectui/smart-recommendation-clean";
import { SegmentedControl } from "@/components/affectui/segmented-control-clean";
import { Switch } from "@/components/affectui/switch-clean";
import { postToHost, type StudioHostEvent, type StudioHostState } from "./bridge";

type NavTab = "chat" | "jobs" | "today" | "settings";

type ChatMessage = {
  id: string;
  role: "You" | "VoxClick";
  text: string;
  artifacts?: string[];
  nextActions?: string[];
};

type ToolItem = {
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

const SLASH_COMMANDS = [
  { cmd: "/job ", label: "Run autonomous background job" },
  { cmd: "/explain ", label: "Launch interactive 3D explainer" },
  { cmd: "/rag ", label: "Query local indexed documents" },
  { cmd: "/browser ", label: "Control active Chrome tab" },
  { cmd: "/blackout", label: "Toggle offline privacy blackout" },
];

export default function App() {
  const [tab, setTab] = useState<NavTab>("chat");
  const [prompt, setPrompt] = useState("");
  const [mode, setMode] = useState<"Command" | "Dictate" | "Job">("Command");
  const [thinkingPhase, setThinkingPhase] = useState<string | null>(null);
  const [thinkingDone, setThinkingDone] = useState(false);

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

  const [messages, setMessages] = useState<ChatMessage[]>([
    {
      id: "welcome",
      role: "VoxClick",
      text: "Talk, it clicks. Ask me anything, drop a PDF/Excel, or type /job to run an autonomous background workflow.",
      nextActions: ["Morning Briefing", "Find 5 remote AI jobs & export Excel", "Explain Binary Search in 3D"],
    },
  ]);

  const [tools, setTools] = useState<ToolItem[]>([]);
  const [decisions, setDecisions] = useState<Decision[]>([]);
  const [briefingText, setBriefingText] = useState("Click Refresh to load today's deterministic briefing.");
  const [continuityText, setContinuityText] = useState("Click Refresh to load entity continuity.");
  const streamEndRef = useRef<HTMLDivElement>(null);

  const [recommendations] = useState<Recommendation[]>([
    {
      id: "rec-briefing",
      label: "Run Morning Briefing",
      reason: "Summarize today's diary, reminders, weather, and open commitments.",
      signal: 3,
    },
    {
      id: "rec-blackout",
      label: "Enable Blackout Mode",
      reason: "Lock all tools to local STT + local LLM with zero outbound network calls.",
      signal: 2,
    },
  ]);

  const activeSteps = useMemo<ProgressStep[]>(() => {
    if (tools.length === 0) {
      return [
        { id: "s1", label: "Ready for voice or text command", done: true },
        { id: "s2", label: "Live screen & browser bridge standing by", done: true },
      ];
    }
    return tools.slice(-5).map((t) => ({
      id: t.id,
      label: t.summary || t.name,
      done: t.status === "success",
    }));
  }, [tools]);

  useEffect(() => {
    window.__voxclickDispatch = (ev: StudioHostEvent) => {
      if (!ev || typeof ev !== "object") return;
      switch (ev.type) {
        case "state":
          setHostState((prev) => ({ ...prev, ...ev.payload }));
          break;
        case "message":
          setMessages((prev) => [
            ...prev,
            { id: ev.id || `${Date.now()}-${Math.random()}`, role: ev.role, text: ev.text },
          ]);
          setThinkingPhase(null);
          break;
        case "phase":
          setThinkingPhase(ev.phase);
          setThinkingDone(Boolean(ev.done));
          break;
        case "tool":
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
        case "result":
          setThinkingPhase(null);
          setMessages((prev) => [
            ...prev,
            {
              id: `res-${Date.now()}`,
              role: "VoxClick",
              text: ev.answer,
              artifacts: ev.artifacts,
              nextActions: ev.nextActions,
            },
          ]);
          break;
        case "decision":
          setDecisions((prev) => [
            ...prev.filter((d) => d.id !== ev.id),
            { id: ev.id, title: ev.title, detail: ev.detail, primary: ev.primary, secondary: ev.secondary },
          ]);
          break;
        case "briefing":
          setBriefingText(ev.text);
          break;
        case "continuity":
          setContinuityText(ev.text);
          break;
      }
    };
    postToHost("studio_ready");
    return () => {
      delete window.__voxclickDispatch;
    };
  }, []);

  useEffect(() => {
    streamEndRef.current?.scrollIntoView({ behavior: "smooth" });
  }, [messages, tools, thinkingPhase]);

  const sendPrompt = (overrideText?: string) => {
    const raw = (overrideText ?? prompt).trim();
    if (!raw) return;
    setMessages((prev) => [...prev, { id: `u-${Date.now()}`, role: "You", text: raw }]);
    if (!overrideText) setPrompt("");

    const isJob = mode === "Job" || raw.toLowerCase().startsWith("/job ") || raw.toLowerCase().startsWith("job:");
    setThinkingPhase(isJob ? "Starting autonomous job…" : "Thinking…");
    setThinkingDone(false);

    if (!postToHost("submit_prompt", { text: raw, mode: isJob ? "Job" : mode })) {
      setTimeout(() => {
        setThinkingPhase(null);
        setMessages((prev) => [
          ...prev,
          { id: `a-${Date.now()}`, role: "VoxClick", text: `Preview mode: "${raw}" received.` },
        ]);
      }, 450);
    }
  };

  const showSlash = prompt.startsWith("/");

  return (
    <div className="flex h-screen w-screen overflow-hidden bg-[var(--bg-full)] text-[var(--text-primary)]">
      {/* BoardUI-style Sidebar */}
      <aside className="flex w-64 shrink-0 flex-col border-r border-[var(--border-subtle)] bg-[var(--bg-primary)]">
        <div className="flex items-center justify-between px-4 py-4 border-b border-[var(--border-subtle)]">
          <div className="flex items-center gap-2.5">
            <div className="flex h-8 w-8 items-center justify-center rounded-xl bg-blue-500/15 text-blue-400 border border-blue-500/30">
              <RiSparkling2Line size={17} />
            </div>
            <div>
              <div className="text-sm font-semibold tracking-tight">VoxClick</div>
              <div className="text-[11px] text-[var(--text-muted)]">Talk, it clicks</div>
            </div>
          </div>
          {hostState.blackout && (
            <span className="rounded-full bg-emerald-500/15 px-2 py-0.5 text-[10px] font-semibold text-emerald-400 border border-emerald-500/30">
              PRIVATE
            </span>
          )}
        </div>

        <nav className="flex flex-col gap-1 p-2.5">
          {[
            { id: "chat" as const, label: "Chat & Agent", icon: RiChat3Line },
            { id: "jobs" as const, label: "Jobs & Runs", icon: RiBriefcase4Line },
            { id: "today" as const, label: "Today & Memory", icon: RiBookOpenLine },
            { id: "settings" as const, label: "Settings", icon: RiSettings3Line },
          ].map((item) => {
            const Icon = item.icon;
            const active = tab === item.id;
            return (
              <button
                key={item.id}
                onClick={() => setTab(item.id)}
                className={`flex items-center gap-2.5 rounded-xl px-3 py-2 text-left text-xs font-medium transition-colors duration-150 ${
                  active
                    ? "bg-[var(--bg-secondary)] text-[var(--text-primary)] border border-[var(--border-subtle)]"
                    : "text-[var(--text-secondary)] hover:bg-[var(--bg-hover)] hover:text-[var(--text-primary)]"
                }`}
              >
                <Icon size={16} />
                <span>{item.label}</span>
              </button>
            );
          })}
        </nav>

        <div className="mt-auto border-t border-[var(--border-subtle)] p-3 space-y-2">
          <div className="rounded-xl bg-[var(--bg-secondary)] border border-[var(--border-subtle)] p-2.5">
            <div className="text-[10px] uppercase tracking-wider text-[var(--text-muted)]">Active Window</div>
            <div className="mt-0.5 truncate text-xs font-medium text-[var(--text-primary)]">
              {hostState.activeApp || "Desktop"}
            </div>
          </div>
          <button
            onClick={() => postToHost("open_native_settings")}
            className="flex w-full items-center justify-between rounded-xl border border-[var(--border-subtle)] bg-[var(--bg-secondary)] px-3 py-2 text-xs text-[var(--text-secondary)] hover:bg-[var(--bg-hover)] hover:text-[var(--text-primary)] transition-colors"
          >
            <span>All Native Settings</span>
            <RiExternalLinkLine size={14} />
          </button>
        </div>
      </aside>

      {/* Main Content Area */}
      <main className="flex flex-1 flex-col min-w-0">
        {/* Top Bar */}
        <header className="flex items-center justify-between border-b border-[var(--border-subtle)] bg-[var(--bg-primary)]/70 px-6 py-3 backdrop-blur">
          <div className="flex items-center gap-3">
            <h1 className="text-sm font-semibold">
              {tab === "chat" && "Agent Workspace"}
              {tab === "jobs" && "Autonomous Jobs & Execution"}
              {tab === "today" && "Today Briefing & Continuity"}
              {tab === "settings" && "Quick Settings & Privacy"}
            </h1>
            {thinkingPhase && (
              <ThinkingLoader
                phases={[thinkingPhase]}
                done={thinkingDone}
                size="sm"
                variant="pill"
              />
            )}
          </div>
          <div className="flex items-center gap-2">
            <button
              onClick={() => postToHost("attach_file")}
              className="flex items-center gap-1.5 rounded-full border border-[var(--border-subtle)] bg-[var(--bg-secondary)] px-3 py-1.5 text-xs text-[var(--text-secondary)] hover:text-[var(--text-primary)]"
            >
              <RiAttachment2 size={14} />
              <span>Attach</span>
            </button>
            <button
              onClick={() => postToHost("ask_screen")}
              className="flex items-center gap-1.5 rounded-full border border-[var(--border-subtle)] bg-[var(--bg-secondary)] px-3 py-1.5 text-xs text-[var(--text-secondary)] hover:text-[var(--text-primary)]"
            >
              <RiApps2Line size={14} />
              <span>Ask Screen</span>
            </button>
          </div>
        </header>

        {/* TAB 1: CHAT & AGENT */}
        {tab === "chat" && (
          <div className="flex flex-1 flex-col min-h-0">
            <div className="flex-1 overflow-y-auto px-6 py-5 space-y-4">
              {decisions.length > 0 && (
                <div className="max-w-2xl">
                  <DecisionInbox
                    decisions={decisions}
                    onDecide={(d, answer) => postToHost("decision_reply", { id: d.id, answer })}
                  />
                </div>
              )}

              {messages.map((m) => (
                <div
                  key={m.id}
                  className={`flex flex-col max-w-2xl ${m.role === "You" ? "ml-auto items-end" : "items-start"}`}
                >
                  <span className="mb-1 text-[11px] font-medium text-[var(--text-muted)]">{m.role}</span>
                  <div
                    className={`rounded-2xl px-4 py-3 text-sm leading-relaxed border ${
                      m.role === "You"
                        ? "bg-blue-600/15 border-blue-500/30 text-[var(--text-primary)]"
                        : "bg-[var(--bg-secondary)] border-[var(--border-subtle)] text-[var(--text-primary)]"
                    }`}
                  >
                    <p className="whitespace-pre-wrap">{m.text}</p>
                    {m.artifacts && m.artifacts.length > 0 && (
                      <div className="mt-3 flex flex-wrap gap-2">
                        {m.artifacts.map((art) => (
                          <button
                            key={art}
                            onClick={() => postToHost("open_artifact", { path: art })}
                            className="inline-flex items-center gap-1.5 rounded-full border border-[var(--border-strong)] bg-[var(--bg-primary)] px-3 py-1 text-xs font-medium text-blue-400 hover:bg-[var(--bg-hover)]"
                          >
                            <RiExternalLinkLine size={13} />
                            <span>{art.split(/[\\/]/).pop() || art}</span>
                          </button>
                        ))}
                      </div>
                    )}
                    {m.nextActions && m.nextActions.length > 0 && (
                      <div className="mt-3 flex flex-wrap gap-1.5">
                        {m.nextActions.map((act) => (
                          <button
                            key={act}
                            onClick={() => sendPrompt(act)}
                            className="rounded-full border border-[var(--border-subtle)] bg-[var(--bg-primary)] px-3 py-1 text-xs text-[var(--text-secondary)] hover:text-[var(--text-primary)] hover:border-[var(--border-strong)]"
                          >
                            {act}
                          </button>
                        ))}
                      </div>
                    )}
                  </div>
                </div>
              ))}

              {tools.length > 0 && (
                <div className="max-w-2xl space-y-2">
                  {tools.slice(-4).map((t) => (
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
                </div>
              )}
              <div ref={streamEndRef} />
            </div>

            {/* Prompt-Kit Style Rich Composer */}
            <div className="border-t border-[var(--border-subtle)] bg-[var(--bg-primary)] px-6 py-4">
              {showSlash && (
                <div className="mb-2.5 flex flex-wrap gap-1.5">
                  {SLASH_COMMANDS.map((s) => (
                    <button
                      key={s.cmd}
                      onClick={() => setPrompt(s.cmd)}
                      className="inline-flex items-center gap-1.5 rounded-full border border-[var(--border-subtle)] bg-[var(--bg-secondary)] px-3 py-1 text-xs text-[var(--text-secondary)] hover:text-[var(--text-primary)]"
                    >
                      <RiTerminalBoxLine size={13} className="text-blue-400" />
                      <span className="font-mono">{s.cmd.trim()}</span>
                    </button>
                  ))}
                </div>
              )}
              <div className="rounded-2xl border border-[var(--border-subtle)] bg-[var(--bg-secondary)] p-3 focus-within:border-[var(--border-strong)]">
                <textarea
                  value={prompt}
                  onChange={(e) => setPrompt(e.target.value)}
                  onKeyDown={(e) => {
                    if (e.key === "Enter" && !e.shiftKey) {
                      e.preventDefault();
                      sendPrompt();
                    }
                  }}
                  placeholder="Ask VoxClick anything, or type / for commands…"
                  rows={2}
                  className="w-full resize-none bg-transparent text-sm text-[var(--text-primary)] placeholder:text-[var(--text-muted)] focus:outline-none"
                />
                <div className="mt-2 flex items-center justify-between pt-2 border-t border-[var(--border-subtle)]">
                  <div className="flex items-center gap-2">
                    <SegmentedControl
                      options={[
                        { value: "Command", label: "Command" },
                        { value: "Dictate", label: "Dictate" },
                        { value: "Job", label: "Job" },
                      ]}
                      value={mode}
                      onChange={(v) => setMode(v as "Command" | "Dictate" | "Job")}
                    />
                  </div>
                  <div className="flex items-center gap-2">
                    <button
                      onClick={() => postToHost("toggle_voice")}
                      className="flex h-8 w-8 items-center justify-center rounded-xl border border-[var(--border-subtle)] bg-[var(--bg-primary)] text-[var(--text-secondary)] hover:text-[var(--text-primary)]"
                      title="Voice input"
                    >
                      <RiMicLine size={16} />
                    </button>
                    <button
                      onClick={() => sendPrompt()}
                      disabled={!prompt.trim()}
                      className="flex h-8 items-center gap-1.5 rounded-xl bg-blue-600 px-3.5 text-xs font-semibold text-white hover:bg-blue-500 disabled:opacity-40"
                    >
                      <span>Send</span>
                      <RiSendPlane2Fill size={14} />
                    </button>
                  </div>
                </div>
              </div>
            </div>
          </div>
        )}

        {/* TAB 2: JOBS & RUNS */}
        {tab === "jobs" && (
          <div className="flex-1 overflow-y-auto p-6 space-y-6">
            <div className="grid grid-cols-3 gap-4 max-w-4xl">
              {[
                { label: "Background Jobs", value: String(hostState.jobs.length) },
                { label: "Tool Calls", value: String(tools.length) },
                { label: "Privacy Mode", value: hostState.blackout ? "Blackout ON" : "Standard" },
              ].map((stat) => (
                <div
                  key={stat.label}
                  className="rounded-2xl border border-[var(--border-subtle)] bg-[var(--bg-secondary)] p-4"
                >
                  <div className="text-xs text-[var(--text-muted)]">{stat.label}</div>
                  <div className="mt-1 text-xl font-semibold">{stat.value}</div>
                </div>
              ))}
            </div>

            <div className="grid grid-cols-1 lg:grid-cols-2 gap-6 max-w-4xl">
              <ProgressTracker title="Live Execution" steps={activeSteps} />
              <ChangeSummary
                title="Session Summary"
                period="Live"
                changes={[
                  { label: "Notch + Studio", change: "Synced via WebView2", tone: "good" },
                  { label: "Active Mode", change: mode, tone: "neutral" },
                ]}
              />
            </div>

            <div className="max-w-4xl rounded-2xl border border-[var(--border-subtle)] bg-[var(--bg-secondary)] overflow-hidden">
              <div className="flex items-center justify-between px-4 py-3 border-b border-[var(--border-subtle)]">
                <span className="text-xs font-semibold">Saved Job Workspaces</span>
                <button
                  onClick={() => postToHost("refresh_jobs")}
                  className="inline-flex items-center gap-1 text-xs text-[var(--text-secondary)] hover:text-[var(--text-primary)]"
                >
                  <RiRefreshLine size={14} />
                  <span>Refresh</span>
                </button>
              </div>
              {hostState.jobs.length === 0 ? (
                <div className="p-6 text-xs text-[var(--text-muted)]">
                  No jobs yet. Switch to Chat and ask: &ldquo;/job find 5 jobs and export Excel&rdquo;.
                </div>
              ) : (
                <div className="divide-y divide-[var(--border-subtle)]">
                  {hostState.jobs.map((j) => (
                    <div key={j.id} className="flex items-center justify-between px-4 py-3">
                      <div>
                        <div className="text-xs font-semibold">{j.title}</div>
                        <div className="text-[11px] text-[var(--text-muted)]">
                          {j.status} · {j.updatedAt}
                        </div>
                      </div>
                      <button
                        onClick={() => postToHost("open_artifact", { path: j.reportPath || j.folderPath || "" })}
                        className="rounded-lg border border-[var(--border-subtle)] bg-[var(--bg-primary)] px-3 py-1 text-xs hover:bg-[var(--bg-hover)]"
                      >
                        Open
                      </button>
                    </div>
                  ))}
                </div>
              )}
            </div>
          </div>
        )}

        {/* TAB 3: TODAY & MEMORY */}
        {tab === "today" && (
          <div className="flex-1 overflow-y-auto p-6 space-y-6 max-w-4xl">
            <SmartRecommendation
              title="Suggested Next Steps"
              options={recommendations}
              onAccept={(opt) => {
                if (opt.id === "rec-briefing") postToHost("fetch_briefing");
                if (opt.id === "rec-blackout") postToHost("update_setting", { key: "blackout", value: true });
              }}
            />

            <div className="grid grid-cols-1 md:grid-cols-2 gap-4">
              <div className="rounded-2xl border border-[var(--border-subtle)] bg-[var(--bg-secondary)] p-4">
                <div className="flex items-center justify-between mb-2">
                  <span className="text-xs font-semibold">Morning Briefing</span>
                  <button
                    onClick={() => postToHost("fetch_briefing")}
                    className="text-xs text-blue-400 hover:underline"
                  >
                    Refresh
                  </button>
                </div>
                <pre className="whitespace-pre-wrap text-xs text-[var(--text-secondary)] font-sans">
                  {briefingText}
                </pre>
              </div>

              <div className="rounded-2xl border border-[var(--border-subtle)] bg-[var(--bg-secondary)] p-4">
                <div className="flex items-center justify-between mb-2">
                  <span className="text-xs font-semibold">Entity Continuity</span>
                  <button
                    onClick={() => postToHost("fetch_continuity")}
                    className="text-xs text-blue-400 hover:underline"
                  >
                    Refresh
                  </button>
                </div>
                <pre className="whitespace-pre-wrap text-xs text-[var(--text-secondary)] font-sans">
                  {continuityText}
                </pre>
              </div>
            </div>
          </div>
        )}

        {/* TAB 4: SETTINGS */}
        {tab === "settings" && (
          <div className="flex-1 overflow-y-auto p-6 space-y-5 max-w-2xl">
            <div className="rounded-2xl border border-[var(--border-subtle)] bg-[var(--bg-secondary)] p-5 space-y-4">
              <div className="flex items-center gap-2 text-xs font-semibold text-[var(--text-secondary)]">
                <RiShieldCheckLine size={16} className="text-emerald-400" />
                <span>Voice & Privacy Controls</span>
              </div>

              <div className="flex items-center justify-between py-2 border-b border-[var(--border-subtle)]">
                <div>
                  <div className="text-sm font-medium">Blackout Privacy Mode</div>
                  <div className="text-xs text-[var(--text-muted)]">
                    Forces local STT/LLM and blocks all network tools.
                  </div>
                </div>
                <Switch
                  checked={hostState.blackout}
                  onChange={(e) => {
                    const v = e.target.checked;
                    setHostState((s) => ({ ...s, blackout: v }));
                    postToHost("update_setting", { key: "blackout", value: v });
                  }}
                />
              </div>

              <div className="flex items-center justify-between py-2 border-b border-[var(--border-subtle)]">
                <div>
                  <div className="text-sm font-medium">Spoken Voice Replies</div>
                  <div className="text-xs text-[var(--text-muted)]">Read short confirmations aloud.</div>
                </div>
                <Switch
                  checked={hostState.voiceOn}
                  onChange={(e) => {
                    const v = e.target.checked;
                    setHostState((s) => ({ ...s, voiceOn: v }));
                    postToHost("update_setting", { key: "voiceOn", value: v });
                  }}
                />
              </div>

              <div className="flex items-center justify-between py-2">
                <div>
                  <div className="text-sm font-medium">Voice Style Preset</div>
                  <div className="text-xs text-[var(--text-muted)]">Adjusts Nixi tone & speech cadence.</div>
                </div>
                <SegmentedControl
                  options={[
                    { value: "nixi", label: "Nixi" },
                    { value: "operator", label: "Operator" },
                    { value: "calm", label: "Calm" },
                    { value: "witty", label: "Witty" },
                  ]}
                  value={hostState.voiceStyle || "nixi"}
                  onChange={(v) => {
                    setHostState((s) => ({ ...s, voiceStyle: v }));
                    postToHost("update_setting", { key: "voiceStyle", value: v });
                  }}
                />
              </div>
            </div>

            <button
              onClick={() => postToHost("open_native_settings")}
              className="inline-flex items-center gap-2 rounded-xl border border-[var(--border-subtle)] bg-[var(--bg-secondary)] px-4 py-2.5 text-xs font-medium hover:bg-[var(--bg-hover)]"
            >
              <RiCheckLine size={15} className="text-blue-400" />
              <span>Open Full Provider, API Key & Shortcut Settings</span>
            </button>
          </div>
        )}
      </main>
    </div>
  );
}
