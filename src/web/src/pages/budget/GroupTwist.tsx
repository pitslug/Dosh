/** Folds a category group: the button on its heading row (or Board heading) that hides or shows its categories. */
export function GroupTwist({ name, open, onToggle }: { name: string; open: boolean; onToggle: () => void }) {
  return (
    <button type="button" className="twist" aria-expanded={open} aria-label={open ? `Hide categories in ${name}` : `Show categories in ${name}`}
      onClick={(e) => { e.stopPropagation(); onToggle(); }}>{open ? '▾' : '▸'}</button>
  );
}

/** What each layout needs to fold its groups: which are collapsed and how to fold one. */
export interface GroupFolding {
  shutGroups: ReadonlySet<string>;
  onToggleGroup: (groupId: string) => void;
}
