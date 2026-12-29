import { useEffect, useState } from "react";
import {
  RiApps2Line,
  RiCheckLine,
  RiCloseLine,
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
import { SegmentedControl } from "@/components/affectui/segmented-control-clean";
import { Switch } from "@/components/affectui/switch-clean";
import { postToHost, type StudioHostEvent, type StudioHostState } from "./bridge";

type NotchMusic = {
  playing: boolean;
  title: string;
  artist?: string;
};

export default function NotchApp() {
  const [open, setOpen] = useState(false);
  const [activeTab, setActiveTab] = useState(0);
  const [sideOpen, setSideOpen] = useState(false);
  const [phase, setPhase] = useState<string | null>(null);
  const [phaseDone, setPhaseDone] = useState(false);
  const [lastReply, setLastReply] = useState("Hold Ctrl+Space to talk, or type below.");
  const [music, setMusic] = useState<NotchMusic>({ playing: false, title: "" });
  const [decisions, setDecisions] = useState<Decision[]>([]);
  const [lastTool, setLastTool] = useState<{
    id: string;
    name: string;
    summary?: string;
    status: ToolCallStatus;
    startedAt: number;
  } | null>(null);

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
    // Transparent body for WebView2 layered notch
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
          if (e.role === "VoxClick") {
            setLastReply(e.text);
            setPhase(null);
          }
          break;
        case "tool":
          setLastTool({
            id: e.id,
            name: e.name,
            summary: e.summary,
            status: e.status,
            startedAt: Date.now(),
          });
          break;
        case "decision":
          setDecisions([{ id: e.id, title: e.title, detail: e.detail, primary: e.primary, secondary: e.secondary }]);
          break;
        default:
          if ("playing" in e && "title" in e) {
            setMusic({ playing: Boolean(e.playing), title: String(e.title || ""), artist: String(e.artist || "") });
          }
          if ("open" in e && typeof e.open === "boolean") {
            setOpen(e.open);
          }
          break;
      }
    };

    postToHost("notch_ready");
    return () => {
      delete window.__voxclickDispatch;
    };
  }, []);

  useEffect(() => {
    postToHost("notch_resize", { open, hasDecision: decisions.length > 0, sideOpen, activeTab });
  }, [open, decisions.length, sideOpen, activeTab]);

  const islandSize: IslandSize = open
    ? "large"
    : decisions.length > 0
      ? "long"
      : phase || (music.playing && music.title)
        ? "medium"
        : "compact";

  const tabs: DirectionTab[] = [
    {
      id: 0,
      label: "Home",
      content: (
        <div className="space-y-2.5 text-left">
          <div className="flex items-center justify-between rounded-xl border border-white/10 bg-zinc-900/80 px-3 py-2">
            <div>
              <div className="text-[11px] font-semibold text-zinc-100">
                {hostState.blackout ? "Private Blackout Active" : "VoxClick Ready"}
              </div>
              <div className="text-[11px] text-zinc-400 truncate max-w-[300px]">
                {hostState.activeApp || "Desktop"} · {hostState.coreMode}
              </div>
            </div>
            <button
              type="button"
              onClick={() => postToHost("open_studio")}
              className="inline-flex items-center gap-1 rounded-full bg-blue-600 px-3 py-1 text-[11px] font-medium text-white hover:bg-blue-500"
            >
              <span>Studio</span>
              <RiExternalLinkLine size={12} />
            </button>
          </div>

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
                  <span className="truncate max-w-[260px]">
                    {music.title ? `${music.title}${music.artist ? ` · ${music.artist}` : ""}` : "Media & Quick Drawer"}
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
              <button
                type="button"
                onClick={() => postToHost("ask_screen")}
                className="inline-flex items-center gap-1 rounded-full border border-white/10 bg-zinc-800 px-3 py-1 text-[11px] text-zinc-200 hover:text-white"
              >
                <RiApps2Line size={12} />
                <span>Ask Screen</span>
              </button>
            </div>
          </SidePanel>

          <GooeyInput
            placeholder="Ask VoxClick or type /job…"
            onVoice={() => postToHost("toggle_voice")}
            onSubmit={(text) => {
              setPhase("Thinking…");
              setPhaseDone(false);
              postToHost("submit_prompt", { text, mode: text.startsWith("/job ") ? "Job" : hostState.coreMode });
            }}
          />
        </div>
      ),
    },
    {
      id: 1,
      label: "Chat",
      content: (
        <div className="space-y-2.5 text-left">
          <div className="rounded-xl border border-white/10 bg-zinc-900/85 p-3">
            <div className="mb-1.5 flex items-center justify-between">
              <ThinkingLoader
                phases={[phase || "Ready"]}
                done={!phase || phaseDone}
                doneLabel="Ready"
                size="sm"
                variant="plain"
              />
              <button
                type="button"
                onClick={() => postToHost("open_studio")}
                className="text-[11px] text-blue-400 hover:underline"
              >
                Expand →
              </button>
            </div>
            <p className="text-xs leading-relaxed text-zinc-200 line-clamp-3">{lastReply}</p>
          </div>

          {lastTool && (
            <ToolCallCard
              name={lastTool.name}
              summary={lastTool.summary}
              status={lastTool.status}
              startedAt={lastTool.startedAt}
            />
          )}

          <GooeyInput
            placeholder="Reply or ask anything…"
            onVoice={() => postToHost("toggle_voice")}
            onSubmit={(text) => {
              setPhase("Thinking…");
              setPhaseDone(false);
              postToHost("submit_prompt", { text, mode: "Command" });
            }}
          />
        </div>
      ),
    },
    {
      id: 2,
      label: "Jobs",
      content: (
        <div className="space-y-2 text-left">
          <div className="flex items-center justify-between px-1">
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

          {hostState.jobs.length === 0 ? (
            <div className="rounded-xl border border-white/10 bg-zinc-900/75 p-3 text-xs text-zinc-400">
              No background jobs yet. Type <span className="font-mono text-zinc-200">/job …</span> in Chat.
            </div>
          ) : (
            <div className="space-y-1.5 max-h-[168px] overflow-y-auto pr-0.5">
              {hostState.jobs.slice(0, 4).map((job) => (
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
      label: "Settings",
      content: (
        <div className="space-y-2.5 text-left">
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
            <span>All Settings →</span>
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
              <span className="truncate text-xs font-medium text-zinc-200">
                {music.title}
              </span>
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
                  setOpen(false);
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

        {/* Expanded 4-Tab DirectionAwareTabs */}
        {open && (
          <div className="px-3.5 pb-3.5 pt-0.5">
            <DirectionAwareTabs
              tabs={tabs}
              activeTab={activeTab}
              onChange={(id) => setActiveTab(id)}
            />
          </div>
        )}
      </DynamicIsland>
    </div>
  );
}
