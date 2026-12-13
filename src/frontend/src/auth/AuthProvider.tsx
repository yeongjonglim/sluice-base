import { AuthContext } from "@/auth/AuthContext.tsx";
import type { ReactNode } from "react";
import type { MeResponse } from "@/api/hooks.ts";

export function AuthProvider({ user, children }: { user: MeResponse; children: ReactNode }) {
  return <AuthContext value={{ user }}>{children}</AuthContext>;
}
