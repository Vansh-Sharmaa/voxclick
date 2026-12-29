"use client";

import { useState } from "react";
import { AnimatePresence, motion } from "motion/react";
import { RiMicLine, RiSendPlane2Fill, RiSparkling2Line } from "@remixicon/react";
import { cn } from "@/lib/utils";

export function GooeyInput({
  placeholder = "Ask VoxClick…",
  onSubmit,
  onVoice,
  className,
}: {
  placeholder?: string;
  onSubmit: (text: string) => void;
  onVoice?: () => void;
  className?: string;
}) {
  const [expanded, setExpanded] = useState(false);
  const [value, setValue] = useState("");

  const submit = () => {
    const clean = value.trim();
    if (!clean) return;
    onSubmit(clean);
    setValue("");
  };

  return (
    <div className={cn("relative w-full", className)}>
      <motion.div
        layout
        transition={{ type: "spring", stiffness: 460, damping: 30 }}
        className="flex items-center gap-2 rounded-full border border-white/12 bg-zinc-900/95 px-2.5 py-1.5 shadow-inner"
      >
        <button
          type="button"
          onClick={() => setExpanded((e) => !e)}
          className="flex h-7 w-7 shrink-0 items-center justify-center rounded-full bg-blue-500/20 text-blue-400 hover:bg-blue-500/30 transition-colors"
          title="Toggle prompt input"
        >
          <RiSparkling2Line size={14} />
        </button>

        <AnimatePresence mode="wait">
          {expanded ? (
            <motion.input
              key="input"
              initial={{ opacity: 0, width: 40 }}
              animate={{ opacity: 1, width: "100%" }}
              exit={{ opacity: 0, width: 40 }}
              autoFocus
              value={value}
              onChange={(e) => setValue(e.target.value)}
              onKeyDown={(e) => {
                if (e.key === "Enter") {
                  e.preventDefault();
                  submit();
                } else if (e.key === "Escape") {
                  setExpanded(false);
                }
              }}
              placeholder={placeholder}
              className="w-full bg-transparent text-xs text-zinc-100 placeholder:text-zinc-500 focus:outline-none"
            />
          ) : (
            <motion.button
              key="pill"
              type="button"
              initial={{ opacity: 0 }}
              animate={{ opacity: 1 }}
              exit={{ opacity: 0 }}
              onClick={() => setExpanded(true)}
              className="flex-1 text-left text-xs text-zinc-400 hover:text-zinc-200 transition-colors"
            >
              {placeholder}
            </motion.button>
          )}
        </AnimatePresence>

        {onVoice && (
          <button
            type="button"
            onClick={onVoice}
            className="flex h-7 w-7 shrink-0 items-center justify-center rounded-full bg-zinc-800 text-zinc-300 hover:text-white transition-colors"
            title="Voice input"
          >
            <RiMicLine size={14} />
          </button>
        )}

        {expanded && (
          <motion.button
            initial={{ scale: 0.7, opacity: 0 }}
            animate={{ scale: 1, opacity: 1 }}
            type="button"
            onClick={submit}
            disabled={!value.trim()}
            className="flex h-7 w-7 shrink-0 items-center justify-center rounded-full bg-blue-600 text-white hover:bg-blue-500 disabled:opacity-40"
            title="Send"
          >
            <RiSendPlane2Fill size={13} />
          </motion.button>
        )}
      </motion.div>
    </div>
  );
}
