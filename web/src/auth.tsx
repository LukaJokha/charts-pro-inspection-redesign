import { useQuery, useQueryClient } from "@tanstack/react-query";
import { Navigate, Outlet, useLocation } from "react-router";
import { api, unwrap, ApiError, type S } from "./api";

export function useMe() {
  return useQuery({
    queryKey: ["me"],
    queryFn: async (): Promise<S["MeDto"] | null> => {
      try {
        return await unwrap(api.GET("/api/v1/me"));
      } catch (e) {
        if (e instanceof ApiError && e.status === 401) return null;
        throw e;
      }
    },
    staleTime: 60_000,
  });
}

export async function signIn(email: string, password: string) {
  await unwrap(api.POST("/api/v1/auth/login", { params: { query: { useCookies: true } }, body: { email, password } }));
}

export function useSignOut() {
  const qc = useQueryClient();
  return async () => {
    // Only leave when the server has ended the session: otherwise the login page would send the user straight back.
    const { response } = await api.POST("/api/v1/auth/logout").catch(() => ({ response: null }));
    if (!response || (!response.ok && response.status !== 401)) {
      window.alert("Could not sign out. Check the connection and try again.");
      return;
    }
    qc.clear();
    window.location.assign("/login");
  };
}

export function RequireAuth() {
  const me = useMe();
  const location = useLocation();
  if (me.isPending) return <p className="muted pad">Loading…</p>;
  if (me.isError) return <p className="error pad">Could not reach the server.</p>;
  if (!me.data) return <Navigate to="/login" replace state={{ from: location.pathname + location.search }} />;
  return <Outlet />;
}
