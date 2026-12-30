"use client";

import React, { forwardRef, ReactNode } from "react";
import { AnimatePresence, motion, MotionConfig } from "motion/react";
import useMeasure from "react-use-measure";

import { cn } from "@/lib/utils";

type SidePanelProps = {
  panelOpen: boolean;
  handlePanelOpen: () => void;
  className?: string;
  renderButton?: (handleToggle: () => void) => ReactNode;
  children: ReactNode;
};

const sectionVariants = {
  open: {
    width: "100%",
    transition: {
      duration: 0.28,
      ease: [0.42, 0, 0.58, 1] as const,
    },
  },
  closed: {
    transition: { duration: 0.2, ease: [0.42, 0, 0.58, 1] as const },
  },
};

export const SidePanel = forwardRef<HTMLDivElement, SidePanelProps>(
  ({ panelOpen, handlePanelOpen, className, renderButton, children }, ref) => {
    const [measureRef, bounds] = useMeasure();

    return (
      <MotionConfig transition={{ type: "tween", ease: [0.42, 0, 0.58, 1], duration: 0.35 }}>
        <div ref={ref} className="w-full overflow-hidden">
          <motion.div
            className={cn(
              "rounded-2xl border border-[var(--border-subtle)] bg-[var(--bg-secondary)]",
              className,
            )}
            animate={panelOpen ? "open" : "closed"}
            variants={sectionVariants}
          >
            <motion.div
              animate={{ height: bounds.height > 0 ? bounds.height : "auto" }}
              transition={{ type: "spring", bounce: 0.04, duration: 0.5 }}
            >
              <div ref={measureRef}>
                <div className="flex w-full items-center justify-between px-3 py-2">
                  {renderButton && renderButton(handlePanelOpen)}
                </div>
                <AnimatePresence>
                  {panelOpen && (
                    <motion.div
                      initial={{ opacity: 0, y: -4 }}
                      animate={{ opacity: 1, y: 0 }}
                      exit={{ opacity: 0, y: -4 }}
                      transition={{ duration: 0.2 }}
                      className="px-3 pb-3"
                    >
                      {children}
                    </motion.div>
                  )}
                </AnimatePresence>
              </div>
            </motion.div>
          </motion.div>
        </div>
      </MotionConfig>
    );
  },
);

SidePanel.displayName = "SidePanel";
