/** Positions the existing controls before paint and during later layout changes. */
export function positionDashboardNavigation(horizontal: boolean): boolean {
  const sidebar = document.querySelector<HTMLElement>(".dashboard-sidebar")!;
  const header = document.querySelector<HTMLElement>(".dashboard-topbar")!;
  const middle = header.querySelector<HTMLElement>(".dashboard-header-navigation")!;
  const brand = document.querySelector<HTMLElement>(".brand")!;
  const actions = document.querySelector<HTMLElement>(".dashboard-sidebar-actions")!;
  const navigation = document.querySelector<HTMLElement>(".nav-list")!;
  const utilities = document.querySelector<HTMLElement>(".dashboard-sidebar-status")!;
  document.body.dataset.dashboardHorizontalNavigation = String(horizontal);
  const parent = horizontal ? header : sidebar;
  if (brand.parentElement === parent) return false;
  if (horizontal) {
    header.prepend(brand);
    middle.append(actions, navigation);
    header.append(utilities);
  }
  else sidebar.append(brand, actions, navigation, utilities);
  return true;
}
