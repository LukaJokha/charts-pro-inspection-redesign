import { lazy, Suspense } from "react";
import { Route, Routes } from "react-router";
import { RequireAuth } from "./auth";
import { Shell } from "./components/Shell";
import { LoginPage } from "./pages/LoginPage";
import { ProjectsPage } from "./pages/ProjectsPage";
import { ProjectLayout, ProjectHome } from "./pages/ProjectLayout";

const LateWorkPage = lazy(() => import("./pages/LateWorkPage").then(m => ({ default: m.LateWorkPage })));
const SchedulePage = lazy(() => import("./pages/SchedulePage").then(m => ({ default: m.SchedulePage })));
const SetupPage = lazy(() => import("./pages/SetupPage").then(m => ({ default: m.SetupPage })));
const DraftsPage = lazy(() => import("./pages/DraftsPage").then(m => ({ default: m.DraftsPage })));
const ReviewPage = lazy(() => import("./pages/ReviewPage").then(m => ({ default: m.ReviewPage })));
const ReportsPage = lazy(() => import("./pages/ReportsPage").then(m => ({ default: m.ReportsPage })));
const ReportPage = lazy(() => import("./pages/ReportPage").then(m => ({ default: m.ReportPage })));
const FlatHistoryPage = lazy(() => import("./pages/FlatPages").then(m => ({ default: m.FlatHistoryPage })));
const BuildingPage = lazy(() => import("./pages/BuildingPage").then(m => ({ default: m.BuildingPage })));
const DrawingReviewPage = lazy(() => import("./pages/DrawingReviewPage").then(m => ({ default: m.DrawingReviewPage })));
const AuditPage = lazy(() => import("./pages/AuditPage").then(m => ({ default: m.AuditPage })));

export function App() {
  return (
    <Suspense fallback={<p className="pad muted" role="status">Loading...</p>}>
    <Routes>
      <Route path="/login" element={<LoginPage />} />
      <Route element={<RequireAuth />}>
        <Route element={<Shell />}>
          <Route path="/" element={<ProjectsPage />} />
          <Route path="/projects/:projectId" element={<ProjectLayout />}>
            <Route index element={<ProjectHome />} />
            <Route path="setup" element={<SetupPage />} />
            <Route path="drawings/:drawingId" element={<DrawingReviewPage />} />
            <Route path="drafts" element={<DraftsPage />} />
            <Route path="drafts/:visitId" element={<ReviewPage />} />
            <Route path="reports" element={<ReportsPage />} />
            <Route path="reports/:visitId" element={<ReportPage />} />
            <Route path="flats" element={<BuildingPage />} />
            <Route path="flats/:flatId" element={<FlatHistoryPage />} />
            <Route path="audit" element={<AuditPage />} />
            <Route path="schedule" element={<SchedulePage />} />
            <Route path="late" element={<LateWorkPage />} />
          </Route>
        </Route>
      </Route>
      <Route path="*" element={<p className="pad">Page not found.</p>} />
    </Routes>
    </Suspense>
  );
}
