"use client";

import { ReactNode, useMemo, useState } from "react";
import { AnimatePresence, motion, MotionConfig } from "motion/react";
import useMeasure from "react-use-measure";

import { cn } from "@/lib/utils";

export type DirectionTab = {
  id: number;
  label: string;
  content: ReactNode;
};

interface DirectionAwareTabsProps {
  tabs: DirectionTab[];
  className?: string;
  rounded?: string;
  roundedInner?: string;
  activeTab?: number;
  onChange?: (tabId: number) => void;
}

export function DirectionAwareTabs({
  tabs,
  className,
  rounded,
  roundedInner,
  activeTab: controlledTab,
  onChange,
}: DirectionAwareTabsProps) {
  const [internalTab, setInternalTab] = useState(0);
  const activeTab = controlledTab ?? internalTab;
  const [direction, setDirection] = useState(0);
  const [isAnimating, setIsAnimating] = useState(false);
  const [ref, bounds] = useMeasure();

  const content = useMemo(() => {
    const activeTabContent = tabs.find((tab) => tab.id === activeTab)?.content;
    return activeTabContent || null;
  }, [activeTab, tabs]);

  const handleTabClick = (newTabId: number) => {
    if (newTabId !== activeTab && !isAnimating) {
      const newDirection = newTabId > activeTab ? 1 : -1;
      setDirection(newDirection);
      if (controlledTab === undefined) setInternalTab(newTabId);
      onChange?.(newTabId);
    }
  };

  const variants = {
    initial: (dir: number) => ({
      x: 160 * dir,
      opacity: 0,
      scale: 0.985,
    }),
    active: {
      x: 0,
      opacity: 1,
      scale: 1,
    },
    exit: (dir: number) => ({
      x: -160 * dir,
      opacity: 0,
      scale: 0.985,
    }),
  };

  return (
    <div className="flex w-full flex-col items-center">
      <div
        className={cn(
          "flex cursor-pointer space-x-1 rounded-full border border-[var(--border-subtle)] bg-[var(--bg-secondary)] px-[3px] py-[3px]",
          className,
          rounded,
        )}
      >
        {tabs.map((tab) => (
          <button
            key={tab.id}
            onClick={() => handleTabClick(tab.id)}
            className={cn(
              "relative flex items-center gap-1.5 rounded-full px-3.5 py-1 text-xs font-medium transition focus-visible:outline-none",
              activeTab === tab.id ? "text-[var(--text-primary)]" : "text-[var(--text-secondary)] hover:text-[var(--text-primary)]",
              rounded ? roundedInner : undefined,
            )}
            style={{ WebkitTapHighlightColor: "transparent" }}
          >
            {activeTab === tab.id && (
              <motion.span
                layoutId="notch-tab-bubble"
                className={cn(
                  "absolute inset-0 z-10 border border-[var(--border-strong)] bg-[var(--accent)]/20",
                  rounded ? roundedInner : "rounded-full",
                )}
                transition={{ type: "spring", bounce: 0.19, duration: 0.38 }}
              />
            )}
            <span className="relative z-20">{tab.label}</span>
          </button>
        ))}
      </div>

      <MotionConfig transition={{ duration: 0.35, type: "spring", bounce: 0.18 }}>
        <motion.div
          className="relative mx-auto w-full overflow-hidden"
          initial={false}
          animate={{ height: bounds.height > 0 ? bounds.height : "auto" }}
        >
          <div className="pt-2.5" ref={ref}>
            <AnimatePresence
              custom={direction}
              mode="popLayout"
              onExitComplete={() => setIsAnimating(false)}
            >
              <motion.div
                key={activeTab}
                variants={variants}
                initial="initial"
                animate="active"
                exit="exit"
                custom={direction}
                onAnimationStart={() => setIsAnimating(true)}
                onAnimationComplete={() => setIsAnimating(false)}
              >
                {content}
              </motion.div>
            </AnimatePresence>
          </div>
        </motion.div>
      </MotionConfig>
    </div>
  );
}
