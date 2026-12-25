import { Brand, Icon } from "./Identity";
import { Link, Outlet } from "react-router";
import { useMe, useSignOut } from "../auth";

export function Shell() {
  const me = useMe();
  const signOut = useSignOut();
  return (
    <div className="shell">
      <header className="topbar">
        <Link to="/" className="brand">
          <Brand />
        </Link>
        <div className="topbar-user">
          <span className="avatar" aria-hidden="true">{me.data?.displayName.slice(0,1)}</span>
          <span data-testid="signed-in-as">{me.data?.displayName}</span>
          <button className="link-button" aria-label="Sign out" onClick={signOut}>
            <Icon name="logout" /><span>Sign out</span>
          </button>
        </div>
      </header>
      <main className="page">
        <Outlet />
      </main>
    </div>
  );
}
