"use client";

import { ReactNode } from "react";
import { motion } from "motion/react";
import { cn } from "@/lib/utils";

export type IslandSize =
  | "default"
  | "compact"
  | "compactLong"
  | "medium"
  | "long"
  | "tall"
  | "large"
  | "workspace";

const SIZE_STYLES: Record<IslandSize, { width: number; radius: number }> = {
  default: { width: 200, radius: 999 },
  compact: { width: 170, radius: 999 },
  compactLong: { width: 330, radius: 999 },
  medium: { width: 310, radius: 999 },
  long: { width: 420, radius: 22 },
  tall: { width: 440, radius: 24 },
  large: { width: 540, radius: 24 },
  workspace: { width: 960, radius: 24 },
};

export function DynamicIsland({
  size,
  width,
  className,
  children,
}: {
  size: IslandSize;
  width?: number;
  className?: string;
  children: ReactNode;
}) {
  const target = SIZE_STYLES[size];
  const resolvedWidth = typeof width === "number" ? width : target.width;
  return (
    <motion.div
      initial={false}
      animate={{
        width: resolvedWidth,
        borderRadius: target.radius,
      }}
      transition={{
        type: "spring",
        stiffness: 440,
        damping: 32,
        mass: 0.7,
      }}
      style={{ willChange: "width, border-radius", transform: "translateZ(0)" }}
      className={cn(
        "mx-auto overflow-hidden border border-[var(--border-strong)] bg-[var(--bg-full)] text-[var(--text-primary)] shadow-[0_12px_36px_rgba(0,0,0,0.45)]",
        className,
      )}
    >
      {children}
    </motion.div>
  );
}
