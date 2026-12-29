import { useEffect, useRef, useState } from "react";
import {
  RiApps2Line,
  RiCheckLine,
  RiCloseLine,
  RiContractLeftRightLine,
  RiExpandLeftRightLine,
  RiExternalLinkLine,
  RiMusic2Line,
  RiPauseLine,
  RiPlayLine,
  RiRefreshLine,
  RiSkipForwardLine,
  RiSparkling2Line,
} from "@remixicon/react";
import { DynamicIsland, type IslandSize } from "@/components/ui/dynamic-island";
import { DirectionAwareTabs, type DirectionTab } from "@/components/ui/direction-aware-tabs";
import { SidePanel } from "@/components/ui/side-panel";
import { GooeyInput } from "@/components/ui/gooey-input";
import { ThinkingLoader } from "@/components/affectui/thinking-loader-clean";
import { ToolCallCard, type ToolCallStatus } from "@/components/affectui/tool-call-card-clean";
import { DecisionInbox, type Decision } from "@/components/affectui/decision-inbox-clean";
import { ProgressTracker } from "@/components/affectui/progress-tracker-clean";
import { ChangeSummary } from "@/components/affectui/change-summary-clean";
import { SmartRecommendation } from "@/components/affectui/smart-recommendation-clean";
import { SegmentedControl } from "@/components/affectui/segmented-control-clean";
import { Switch } from "@/components/affectui/switch-clean";
import { postToHost, type StudioHostEvent, type StudioHostState } from "./bridge";

type NotchMusic = {
  playing: boolean;
  title: string;
  artist?: string;
};

type ChatEntry = {
  id: string;
  role: "You" | "VoxClick";
  text: string;
  artifacts?: string[];
};

const MODE_DESCRIPTIONS: Record<string, string> = {
  "Dry run": "Shows what VoxClick would do without touching your screen.",
  Background: "Runs tasks silently without stealing focus.",
  Drive: "Full autonomous screen & keyboard control.",
  Guide: "Draws step-by-step hints on screen without clicking.",
};

export default function NotchApp() {
  const [open, setOpen] = useState(false);
  const [expanded, setExpanded] = useState(false);
  const [activeTab, setActiveTab] = useState(0);
  const [sideOpen, setSideOpen] = useState(false);
  const [execMode, setExecMode] = useState<"Dry run" | "Background" | "Drive" | "Guide">("Drive");
  const [phase, setPhase] = useState<string | null>(null);
  const [phaseDone, setPhaseDone] = useState(false);
  const [messages, setMessages] = useState<ChatEntry[]>([
    {
      id: "init",
      role: "VoxClick",
      text: "Talk, it clicks. Hold Ctrl+Space or type below — everything lives right here inside the Notch.",
    },
  ]);
  const [music, setMusic] = useState<NotchMusic>({ playing: false, title: "" });
  const [decisions, setDecisions] = useState<Decision[]>([]);
  const [briefingText, setBriefingText] = useState("Click Refresh to load today's briefing.");
  const [continuityText, setContinuityText] = useState("Click Refresh to load recent continuity.");
  const [tools, setTools] = useState<
    { id: string; name: string; summary?: string; status: ToolCallStatus; startedAt: number }[]
  >([]);
  const chatEndRef = useRef<HTMLDivElement>(null);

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

  useEffect(() => {
    document.documentElement.style.background = "transparent";
    document.body.style.background = "transparent";

    window.__voxclickDispatch = (ev: StudioHostEvent | Record<string, unknown>) => {
      if (!ev || typeof ev !== "object") return;
      const e = ev as StudioHostEvent & { playing?: boolean; title?: string; artist?: string; open?: boolean };
      switch (e.type) {
        case "state":
          setHostState((prev) => ({ ...prev, ...e.payload }));
          break;
        case "phase":
          setPhase(e.phase);
          setPhaseDone(Boolean(e.done));
          break;
        case "message":
          setMessages((prev) => [
            ...prev.slice(-24),
            { id: e.id || `${Date.now()}-${Math.random()}`, role: e.role, text: e.text },
          ]);
          if (e.role === "VoxClick") setPhase(null);
          break;
        case "result":
          setPhase(null);
          setMessages((prev) => [
            ...prev.slice(-24),
            { id: `res-${Date.now()}`, role: "VoxClick", text: e.answer, artifacts: e.artifacts },
          ]);
          break;
        case "tool":
          setTools((prev) => {
            const idx = prev.findIndex((t) => t.id === e.id);
            const item = {
              id: e.id,
              name: e.name,
              summary: e.summary,
              status: e.status,
              startedAt: idx >= 0 ? prev[idx].startedAt : Date.now(),
            };
            if (idx >= 0) {
              const copy = [...prev];
              copy[idx] = item;
              return copy;
            }
            return [...prev.slice(-5), item];
          });
          break;
        case "decision":
          setDecisions([{ id: e.id, title: e.title, detail: e.detail, primary: e.primary, secondary: e.secondary }]);
          break;
        case "briefing":
          setBriefingText(e.text);
          break;
        case "continuity":
          setContinuityText(e.text);
          break;
        default: {
          const raw = ev as Record<string, unknown>;
          if ("playing" in raw && "title" in raw) {
            setMusic({ playing: Boolean(raw.playing), title: String(raw.title || ""), artist: String(raw.artist || "") });
          }
          if ("open" in raw && typeof raw.open === "boolean") {
            setOpen(raw.open);
          }
          break;
        }
      }
    };

    postToHost("notch_ready");
    return () => {
      delete window.__voxclickDispatch;
    };
  }, []);

  useEffect(() => {
    postToHost("notch_resize", { open, expanded, hasDecision: decisions.length > 0, sideOpen, activeTab });
  }, [open, expanded, decisions.length, sideOpen, activeTab]);

  useEffect(() => {
    chatEndRef.current?.scrollIntoView({ behavior: "smooth" });
  }, [messages, tools]);

  const islandSize: IslandSize = open
    ? expanded
      ? "workspace"
      : "large"
    : decisions.length > 0
      ? "long"
      : phase || (music.playing && music.title)
        ? "medium"
        : "compact";

  const submitNotchPrompt = (text: string) => {
    const clean = text.trim();
    if (!clean) return;
    setMessages((prev) => [...prev.slice(-24), { id: `u-${Date.now()}`, role: "You", text: clean }]);
    setPhase(clean.startsWith("/job ") ? "Running autonomous job…" : "Thinking…");
    setPhaseDone(false);
    setActiveTab(1);
    postToHost("submit_prompt", { text: clean, mode: clean.startsWith("/job ") ? "Job" : hostState.coreMode });
  };

  const tabs: DirectionTab[] = [
    {
      id: 0,
      label: "Home",
      content: (
        <div className="space-y-2.5 text-left">
          <div className="rounded-xl border border-white/10 bg-zinc-900/80 px-3 py-2 space-y-2">
            <div className="flex items-center justify-between">
              <div className="min-w-0">
                <div className="text-[11px] font-semibold text-zinc-100">
                  {hostState.blackout ? "Private Blackout Active" : "VoxClick Ready"}
                </div>
                <div className="text-[10px] text-zinc-400 truncate max-w-[260px]">
                  {MODE_DESCRIPTIONS[execMode]}
                </div>
              </div>
              <div className="flex items-center gap-1.5 shrink-0">
                <button
                  type="button"
                  onClick={() => postToHost("ask_screen")}
                  className="inline-flex items-center gap-1 rounded-full border border-white/10 bg-zinc-800 px-2.5 py-1 text-[11px] text-zinc-200 hover:text-white"
                >
                  <RiApps2Line size={12} />
                  <span>Snip</span>
                </button>
                <button
                  type="button"
                  onClick={() => setExpanded((v) => !v)}
                  className="inline-flex items-center gap-1 rounded-full bg-blue-600 px-2.5 py-1 text-[11px] font-medium text-white hover:bg-blue-500"
                >
                  <span>{expanded ? "Compact" : "Expand"}</span>
                </button>
              </div>
            </div>

            <SegmentedControl
              options={[
                { value: "Dry run", label: "Dry run" },
                { value: "Background", label: "Background" },
                { value: "Drive", label: "Drive" },
                { value: "Guide", label: "Guide" },
              ]}
              value={execMode}
              onChange={(v) => {
                setExecMode(v as "Dry run" | "Background" | "Drive" | "Guide");
                postToHost("set_exec_mode", { mode: v });
              }}
            />
          </div>

          <SmartRecommendation
            title="Quick Actions"
            options={[
              {
                id: "sum-screen",
                label: "Summarize what's on my screen",
                reason: "Captures current screen context and answers right here.",
                signal: 3,
              },
              {
                id: "jobs-excel",
                label: "Find 5 remote AI jobs & export Excel",
                reason: "Runs an autonomous background job and generates a spreadsheet.",
                signal: 2,
              },
            ]}
            onAccept={(opt) => submitNotchPrompt(opt.label)}
          />

          <SidePanel
            panelOpen={sideOpen}
            handlePanelOpen={() => setSideOpen((v) => !v)}
            renderButton={(toggle) => (
              <button
                type="button"
                onClick={toggle}
                className="flex w-full items-center justify-between text-xs text-zinc-300 hover:text-white"
              >
                <span className="inline-flex items-center gap-2">
                  <RiMusic2Line size={14} className="text-blue-400" />
                  <span className="truncate max-w-[300px]">
                    {music.title ? `${music.title}${music.artist ? ` · ${music.artist}` : ""}` : "Media & Quick Controls"}
                  </span>
                </span>
                <span className="text-[11px] text-zinc-400">{sideOpen ? "Hide" : "Open"}</span>
              </button>
            )}
          >
            <div className="flex items-center justify-between gap-2 pt-1">
              <div className="flex items-center gap-1.5">
                <button
                  type="button"
                  onClick={() => postToHost("media_play_pause")}
                  className="flex h-7 w-7 items-center justify-center rounded-full border border-white/10 bg-zinc-800 text-zinc-200 hover:text-white"
                >
                  {music.playing ? <RiPauseLine size={14} /> : <RiPlayLine size={14} />}
                </button>
                <button
                  type="button"
                  onClick={() => postToHost("media_next")}
                  className="flex h-7 w-7 items-center justify-center rounded-full border border-white/10 bg-zinc-800 text-zinc-200 hover:text-white"
                >
                  <RiSkipForwardLine size={14} />
                </button>
              </div>
              <div className="flex items-center gap-1.5">
                <button
                  type="button"
                  onClick={() => submitNotchPrompt("/job Find 5 remote AI jobs and export Excel")}
                  className="rounded-full border border-white/10 bg-zinc-800 px-2.5 py-1 text-[11px] text-zinc-200 hover:text-white"
                >
                  Sample Job
                </button>
              </div>
            </div>
          </SidePanel>

          <GooeyInput
            placeholder="Ask VoxClick or type /job…"
            onVoice={() => postToHost("toggle_voice")}
            onSubmit={submitNotchPrompt}
          />
        </div>
      ),
    },
    {
      id: 1,
      label: "Chat",
      content: (
        <div className="space-y-2.5 text-left">
          <div className="flex items-center justify-between px-0.5">
            <ThinkingLoader
              phases={[phase || "Ready"]}
              done={!phase || phaseDone}
              doneLabel="Ready"
              size="sm"
              variant="plain"
            />
            <span className="text-[10px] text-zinc-500">Mode: {hostState.coreMode}</span>
          </div>

          <div
            className={`space-y-2 overflow-y-auto pr-1 ${expanded ? "max-h-[280px]" : "max-h-[145px]"}`}
          >
            {messages.map((m) => (
              <div
                key={m.id}
                className={`rounded-xl border px-3 py-2 text-xs leading-relaxed ${
                  m.role === "You"
                    ? "ml-10 border-blue-500/30 bg-blue-500/15 text-zinc-100"
                    : "mr-6 border-white/10 bg-zinc-900/90 text-zinc-200"
                }`}
              >
                <div className="mb-0.5 text-[10px] font-semibold text-zinc-400">{m.role}</div>
                <p className="whitespace-pre-wrap">{m.text}</p>
                {m.artifacts && m.artifacts.length > 0 && (
                  <div className="mt-2 flex flex-wrap gap-1.5">
                    {m.artifacts.map((art) => (
                      <button
                        key={art}
                        type="button"
                        onClick={() => postToHost("open_artifact", { path: art })}
                        className="inline-flex items-center gap-1 rounded-full border border-white/15 bg-zinc-800 px-2.5 py-0.5 text-[10px] text-blue-400 hover:text-blue-300"
                      >
                        <RiExternalLinkLine size={11} />
                        <span>{art.split(/[\\/]/).pop() || art}</span>
                      </button>
                    ))}
                  </div>
                )}
              </div>
            ))}
            {tools.slice(-2).map((t) => (
              <ToolCallCard
                key={t.id}
                name={t.name}
                summary={t.summary}
                status={t.status}
                startedAt={t.startedAt}
              />
            ))}
            <div ref={chatEndRef} />
          </div>

          <GooeyInput
            placeholder="Message Nixi or /job…"
            onVoice={() => postToHost("toggle_voice")}
            onSubmit={submitNotchPrompt}
          />
        </div>
      ),
    },
    {
      id: 2,
      label: "Jobs",
      content: (
        <div className="space-y-2.5 text-left">
          <div className="flex items-center justify-between px-0.5">
            <span className="text-[11px] font-medium text-zinc-400">
              Background Jobs ({hostState.jobs.length})
            </span>
            <button
              type="button"
              onClick={() => postToHost("refresh_jobs")}
              className="inline-flex items-center gap-1 text-[11px] text-zinc-400 hover:text-white"
            >
              <RiRefreshLine size={12} />
              <span>Refresh</span>
            </button>
          </div>

          {expanded && (
            <div className="grid grid-cols-2 gap-2.5">
              <ProgressTracker
                title="Live Pipeline"
                steps={
                  tools.length > 0
                    ? tools.slice(-4).map((t) => ({ id: t.id, label: t.summary || t.name, done: t.status === "success" }))
                    : [{ id: "idle", label: "Ready for autonomous job", done: true }]
                }
              />
              <ChangeSummary
                title="Workspace Status"
                period="Live"
                changes={[
                  { label: "Total Jobs", change: `${hostState.jobs.length} saved`, tone: "good" },
                  { label: "Privacy", change: hostState.blackout ? "Blackout ON" : "Standard", tone: "neutral" },
                ]}
              />
            </div>
          )}

          {hostState.jobs.length === 0 ? (
            <div className="rounded-xl border border-white/10 bg-zinc-900/75 p-3 text-xs text-zinc-400">
              No background jobs yet. Type <span className="font-mono text-zinc-200">/job …</span> in Chat.
            </div>
          ) : (
            <div className={`space-y-1.5 overflow-y-auto pr-0.5 ${expanded ? "max-h-[190px]" : "max-h-[168px]"}`}>
              {hostState.jobs.slice(0, expanded ? 8 : 4).map((job) => (
                <div
                  key={job.id}
                  className="flex items-center justify-between rounded-xl border border-white/10 bg-zinc-900/85 px-3 py-2"
                >
                  <div className="min-w-0 pr-2">
                    <div className="truncate text-xs font-medium text-zinc-100">{job.title}</div>
                    <div className="text-[10px] text-zinc-400">
                      {job.status} · {job.updatedAt}
                    </div>
                  </div>
                  <button
                    type="button"
                    onClick={() => postToHost("open_artifact", { path: job.reportPath || job.folderPath || "" })}
                    className="shrink-0 rounded-full border border-white/10 bg-zinc-800 px-2.5 py-1 text-[11px] text-zinc-200 hover:text-white"
                  >
                    Open
                  </button>
                </div>
              ))}
            </div>
          )}
        </div>
      ),
    },
    {
      id: 3,
      label: "Today",
      content: (
        <div className={`space-y-2.5 text-left overflow-y-auto ${expanded ? "max-h-[340px]" : "max-h-[210px]"}`}>
          <div className="rounded-xl border border-white/10 bg-zinc-900/85 p-3">
            <div className="mb-1 flex items-center justify-between">
              <span className="text-[11px] font-semibold text-zinc-200">Morning Briefing</span>
              <button
                type="button"
                onClick={() => postToHost("fetch_briefing")}
                className="text-[11px] text-blue-400 hover:underline"
              >
                Refresh
              </button>
            </div>
            <pre className="whitespace-pre-wrap font-sans text-[11px] leading-relaxed text-zinc-300">
              {briefingText}
            </pre>
          </div>

          <div className="rounded-xl border border-white/10 bg-zinc-900/85 p-3">
            <div className="mb-1 flex items-center justify-between">
              <span className="text-[11px] font-semibold text-zinc-200">Entity Continuity</span>
              <button
                type="button"
                onClick={() => postToHost("fetch_continuity")}
                className="text-[11px] text-blue-400 hover:underline"
              >
                Refresh
              </button>
            </div>
            <pre className="whitespace-pre-wrap font-sans text-[11px] leading-relaxed text-zinc-300">
              {continuityText}
            </pre>
          </div>
        </div>
      ),
    },
    {
      id: 4,
      label: "Settings",
      content: (
        <div className="space-y-2 text-left">
          <div className="flex items-center justify-between rounded-xl border border-white/10 bg-zinc-900/85 px-3 py-2">
            <div>
              <div className="text-xs font-medium text-zinc-100">Blackout Privacy</div>
              <div className="text-[10px] text-zinc-400">Local STT/LLM only</div>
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

          <div className="flex items-center justify-between rounded-xl border border-white/10 bg-zinc-900/85 px-3 py-2">
            <div>
              <div className="text-xs font-medium text-zinc-100">Voice Replies</div>
              <div className="text-[10px] text-zinc-400">Speak confirmations</div>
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

          <div className="flex items-center justify-between rounded-xl border border-white/10 bg-zinc-900/85 px-3 py-2">
            <span className="text-xs font-medium text-zinc-200">Style</span>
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

          <button
            type="button"
            onClick={() => postToHost("open_native_settings")}
            className="flex w-full items-center justify-center gap-1.5 rounded-xl border border-white/10 bg-zinc-900 py-1.5 text-xs font-medium text-zinc-200 hover:bg-zinc-800"
          >
            <RiCheckLine size={14} className="text-blue-400" />
            <span>API Keys, Mic & Shortcuts →</span>
          </button>
        </div>
      ),
    },
  ];

  return (
    <div className="flex w-full justify-center pt-1.5 select-none bg-transparent">
      <DynamicIsland size={islandSize}>
        {/* Compact / Header Strip */}
        <div
          onClick={() => {
            if (!open) setOpen(true);
          }}
          className="flex items-center justify-between px-3.5 py-2 cursor-pointer"
        >
          <div className="flex items-center gap-2 min-w-0">
            <span className="flex h-5 w-5 shrink-0 items-center justify-center rounded-full bg-blue-500/20 text-blue-400">
              <RiSparkling2Line size={12} />
            </span>
            {phase ? (
              <ThinkingLoader phases={[phase]} done={phaseDone} size="sm" variant="plain" />
            ) : music.playing && music.title ? (
              <span className="truncate text-xs font-medium text-zinc-200">{music.title}</span>
            ) : (
              <span className="text-xs font-semibold tracking-tight text-zinc-100">VoxClick</span>
            )}
          </div>

          <div className="flex items-center gap-1.5 shrink-0">
            {hostState.blackout && (
              <span className="rounded-full bg-emerald-500/20 px-2 py-0.5 text-[9px] font-semibold text-emerald-400 border border-emerald-500/30">
                PRIVATE
              </span>
            )}
            {open && (
              <button
                type="button"
                onClick={(e) => {
                  e.stopPropagation();
                  setExpanded((v) => !v);
                }}
                className="flex h-5 w-5 items-center justify-center rounded-full text-zinc-400 hover:bg-white/10 hover:text-white"
                title={expanded ? "Shrink Notch" : "Expand Notch"}
              >
                {expanded ? <RiContractLeftRightLine size={13} /> : <RiExpandLeftRightLine size={13} />}
              </button>
            )}
            {open && (
              <button
                type="button"
                onClick={(e) => {
                  e.stopPropagation();
                  setOpen(false);
                  setExpanded(false);
                }}
                className="flex h-5 w-5 items-center justify-center rounded-full text-zinc-400 hover:bg-white/10 hover:text-white"
                title="Collapse Notch"
              >
                <RiCloseLine size={14} />
              </button>
            )}
          </div>
        </div>

        {/* Auto-Peek Decision Inbox */}
        {!open && decisions.length > 0 && (
          <div className="px-3 pb-3">
            <DecisionInbox
              decisions={decisions}
              onDecide={(d, answer) => {
                postToHost("decision_reply", { id: d.id, answer });
                setTimeout(() => setDecisions([]), 1200);
              }}
            />
          </div>
        )}

        {/* Expanded 5-Tab DirectionAwareTabs */}
        {open && (
          <div className="px-3.5 pb-3 pt-0.5">
            <DirectionAwareTabs
              tabs={tabs}
              activeTab={activeTab}
              onChange={(id) => {
                setActiveTab(id);
                if (id === 3) {
                  postToHost("fetch_briefing");
                  postToHost("fetch_continuity");
                }
              }}
            />
            <div className="mt-2.5 flex items-center justify-between border-t border-white/10 pt-2 text-[10px] text-zinc-500">
              <span className="inline-flex items-center gap-1.5">
                <span className="h-1.5 w-1.5 rounded-full bg-emerald-400" />
                <span>Connected · {execMode}</span>
              </span>
              <span>Approval: smart · Ctrl+Space voice</span>
            </div>
          </div>
        )}
      </DynamicIsland>
    </div>
  );
}
