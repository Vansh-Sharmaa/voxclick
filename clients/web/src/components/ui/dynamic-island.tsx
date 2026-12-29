"use client";

import { ReactNode } from "react";
import { motion } from "motion/react";
import { cn } from "@/lib/utils";

export type IslandSize = "compact" | "medium" | "long" | "large" | "workspace";

const SIZE_STYLES: Record<IslandSize, { width: number; radius: number }> = {
  compact: { width: 170, radius: 999 },
  medium: { width: 310, radius: 999 },
  long: { width: 420, radius: 22 },
  large: { width: 540, radius: 24 },
  workspace: { width: 780, radius: 26 },
};

export function DynamicIsland({
  size,
  className,
  children,
}: {
  size: IslandSize;
  className?: string;
  children: ReactNode;
}) {
  const target = SIZE_STYLES[size];
  return (
    <motion.div
      initial={false}
      animate={{
        width: target.width,
        borderRadius: target.radius,
      }}
      transition={{
        type: "spring",
        stiffness: 380,
        damping: 34,
        mass: 0.8,
      }}
      style={{ willChange: "width, border-radius", transform: "translateZ(0)" }}
      className={cn(
        "mx-auto overflow-hidden border border-white/12 bg-[#09090b]/95 text-zinc-100 shadow-[0_12px_40px_rgba(0,0,0,0.65)]",
        className,
      )}
    >
      {children}
    </motion.div>
  );
}
