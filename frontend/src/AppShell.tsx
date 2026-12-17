import { Outlet, Route, Routes } from 'react-router-dom'
import { Navbar } from './components/Navbar/Navbar.tsx'
import { ConnectionStatusNotice } from './components/ConnectionStatusNotice.tsx'
import { ActionFailureNotice } from './components/ActionFailureNotice.tsx'
import { ScoreVisibilityProvider } from './context/ScoreVisibilityContext.tsx'
import { EntryEditorProvider } from './context/EntryEditorContext.tsx'
import { ActionFailureProvider } from './context/ActionFailureContext.tsx'
import { AppStatusProvider } from './context/AppStatusContext.tsx'
import { CompletionPromptProvider } from './context/CompletionPromptContext.tsx'
import { AnimeRankProvider } from './context/AnimeRankContext.tsx'
import { ContentFilterProvider } from './context/ContentFilterContext.tsx'
import { PageStateProvider } from './state/PageStateContext.tsx'
import { useScrollRestoration } from './hooks/useScrollRestoration.ts'
import { useCardPressFocus } from './hooks/useCardPressFocus.ts'
import { useDropdownPressFocus } from './hooks/useDropdownPressFocus.ts'
import { HomePage } from './pages/HomePage.tsx'
import { SeasonPage } from './pages/SeasonPage.tsx'
import { YearPage } from './pages/YearPage.tsx'
import { TopAnimePage } from './pages/TopAnimePage.tsx'
import { AiringPage } from './pages/AiringPage.tsx'
import { MyListPage } from './pages/MyListPage.tsx'
import { RecapPage } from './pages/RecapPage.tsx'
import { ProfilePage } from './pages/ProfilePage.tsx'
import { SettingsPage } from './pages/SettingsPage.tsx'
import { AnimeDetailPage } from './pages/AnimeDetailPage.tsx'
import { SearchPage } from './pages/SearchPage.tsx'
import { SeriesBrowserPage } from './pages/SeriesBrowserPage.tsx'
import { SeriesPage } from './pages/SeriesPage.tsx'
import { GamesPage } from './pages/GamesPage.tsx'
import { HigherLowerPage } from './pages/HigherLowerPage.tsx'
import { GuessTheAnimePage } from './pages/GuessTheAnimePage.tsx'
import { GuessTheThemePage } from './pages/GuessTheThemePage.tsx'
import { TimelinePage } from './pages/TimelinePage.tsx'
import { ThisOrThatPage } from './pages/ThisOrThatPage.tsx'
import { ComparePage } from './pages/ComparePage.tsx'
import { StudioPage } from './pages/StudioPage.tsx'
import { WrappedPage } from './pages/WrappedPage.tsx'

// Mounted once the "Connect to MAL" gate in App.tsx confirms a token is on
// file. Providers here (score visibility, entry editor, content filter) are
// app-wide, not per-page, since the navbar toggle and the editor overlay are
// used from anywhere in the routed content below. AppStatusProvider wraps
// only the routes, not the whole tree, since it's the one poll the navbar's
// Settings control and the Settings page share
// (navbar-settings-status-indicator design.md D7) — App.tsx's connect gate
// above this component has no navbar to read it. It sits above the navbar's
// layout route and the Wrapped's page alike, so the navbar's status and
// updates are still in hand when I leave a Wrapped
// (make-wrapped-a-full-screen-page design.md D1).
export function AppShell() {
  useCardPressFocus()
  useDropdownPressFocus()
  return (
    <ScoreVisibilityProvider>
      <ContentFilterProvider>
        <AnimeRankProvider>
          <EntryEditorProvider>
            <ActionFailureProvider>
              <CompletionPromptProvider>
                <PageStateProvider>
                  <ScrollRestorationMount />
                  <AppStatusProvider>
                    <Routes>
                      {/* Every page but a year's Wrapped has the navbar and the page frame. */}
                      <Route element={<NavbarLayout />}>
                        <Route path="/" element={<HomePage />} />
                        <Route path="/season" element={<SeasonPage />} />
                        <Route path="/year" element={<YearPage />} />
                        <Route path="/top" element={<TopAnimePage />} />
                        <Route path="/airing" element={<AiringPage />} />
                        <Route path="/my-list" element={<MyListPage />} />
                        <Route path="/recap" element={<RecapPage />} />
                        <Route path="/profile" element={<ProfilePage />} />
                        <Route path="/settings" element={<SettingsPage />} />
                        <Route path="/anime/:id" element={<AnimeDetailPage />} />
                        <Route path="/search" element={<SearchPage />} />
                        <Route path="/series" element={<SeriesBrowserPage />} />
                        <Route path="/series/:animeId" element={<SeriesPage />} />
                        <Route path="/games" element={<GamesPage />} />
                        <Route path="/games/higher-or-lower" element={<HigherLowerPage />} />
                        <Route path="/games/guess-the-anime" element={<GuessTheAnimePage />} />
                        <Route path="/games/guess-the-theme" element={<GuessTheThemePage />} />
                        <Route path="/games/timeline" element={<TimelinePage />} />
                        {/* No navbar link: the ranking pop-up leads here. One route with an
                            optional score, so /ranking and /ranking/8 are the same page
                            instance and the address correction keeps its state. */}
                        <Route path="/ranking/:score?" element={<ThisOrThatPage />} />
                        {/* No navbar link either: My list and Settings lead here. */}
                        <Route path="/compare" element={<ComparePage />} />
                        {/* No navbar link: studio names, studio rows and search's studio
                            suggestions lead here (add-studio-pages design.md D1). */}
                        <Route path="/studio" element={<StudioPage />} />
                        <Route path="*" element={<HomePage />} />
                      </Route>
                      {/* A year's Wrapped fills the window: no navbar, no page frame, and it
                          draws its own <main> (make-wrapped-a-full-screen-page design.md D1). */}
                      <Route path="/wrapped/:year" element={<WrappedPage />} />
                    </Routes>
                  </AppStatusProvider>
                  <ConnectionStatusNotice />
                  <ActionFailureNotice />
                </PageStateProvider>
              </CompletionPromptProvider>
            </ActionFailureProvider>
          </EntryEditorProvider>
        </AnimeRankProvider>
      </ContentFilterProvider>
    </ScoreVisibilityProvider>
  )
}

// The navbar and the page frame around every page but a year's Wrapped, which is a layout route
// so each of them draws inside its own <main>. Leaving a Wrapped mounts the navbar again.
function NavbarLayout() {
  return (
    <>
      <Navbar />
      <main className="page-content">
        <Outlet />
      </main>
    </>
  )
}

// A mount point rather than a call inside AppShell itself: the hook reads
// page-state context via usePageState, which requires a component rendered
// *inside* PageStateProvider, not the component that renders the provider.
function ScrollRestorationMount() {
  useScrollRestoration()
  return null
}
