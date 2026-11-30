/**
 * The app's name as its wordmark. The mark is a D, so it stands in for the first letter only when the configured
 * name begins with one; any other name is shown as plain text. The whole name is always what is read out.
 */
export function Wordmark({ name }: { name: string }) {
  if (!/^d/i.test(name)) return <>{name}</>;
  return (
    <span className="wm">
      <svg className="wm-d" viewBox="12 11 40 42" aria-hidden="true" focusable="false">
        <rect x="13" y="12" width="9.5" height="40" rx="4.75" fill="currentColor" />
        <path d="M30 13.5A18.5 18.5 0 0 1 30 50.5" fill="none" stroke="currentColor" strokeOpacity=".6" strokeWidth="9.5" />
        <path d="M30 13.5A18.5 18.5 0 0 1 44.17 43.89" fill="none" stroke="currentColor" strokeWidth="9.5" />
        <circle cx="31" cy="32" r="5" fill="currentColor" />
      </svg>
      <span aria-hidden="true">{name.slice(1)}</span>
      <span className="sr-only">{name}</span>
    </span>
  );
}
