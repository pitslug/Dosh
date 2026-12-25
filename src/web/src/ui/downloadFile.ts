/** How long a downloaded file's address is kept: a browser may still be reading it after the click returns. */
const KEEP_FILE_MS = 60_000;

/** Saves a file made here, in the browser, through a link it downloads: nothing is sent anywhere. */
export function downloadFile(parts: string[], type: string, name: string) {
  const a = document.createElement('a');
  const href = URL.createObjectURL(new Blob(parts, { type }));
  a.href = href;
  a.download = name;
  document.body.appendChild(a);
  a.click();
  a.remove();
  setTimeout(() => URL.revokeObjectURL(href), KEEP_FILE_MS);
}
