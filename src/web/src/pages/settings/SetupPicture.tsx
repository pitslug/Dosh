import { useEffect, useState } from 'react';

/** The dark squares as one SVG path: a run of them in a line is one bar, and the grid is `size` a side. */
interface Drawing { size: number; path: string }

async function draw(uri: string): Promise<Drawing> {
  const { generate } = await import('lean-qr');
  const code = generate(uri), size = code.size;
  let path = '';
  for (let y = 0; y < size; y++) {
    for (let x = 0; x < size; x++) {
      if (!code.get(x, y)) continue;
      const from = x;
      while (x + 1 < size && code.get(x + 1, y)) x++;
      path += `M${from} ${y}h${x - from + 1}v1h${from - x - 1}z`;
    }
  }
  return { size, path };
}

/**
 * The picture an authenticator app scans (SPEC 4.45), drawn here from the address Start answered: the secret goes to no
 * other server. The library that works out the squares is loaded only when a picture is drawn; the squares are our own
 * SVG elements, never markup from it.
 */
export function SetupPicture({ uri }: { uri: string }) {
  const [drawing, setDrawing] = useState<Drawing | 'failed' | null>(null);
  useEffect(() => {
    let live = true;
    draw(uri).then((d) => { if (live) setDrawing(d); }, () => { if (live) setDrawing('failed'); });
    return () => { live = false; };
  }, [uri]);
  if (drawing === 'failed') return <p className="note">The picture could not be drawn. Type the setup key into your app instead.</p>;
  return (
    <div className="sf-qr" style={{ flex: '0 0 auto' }}>
      {drawing && (
        <svg role="img" aria-label="Picture to scan with your authenticator app" viewBox={`0 0 ${drawing.size} ${drawing.size}`} shapeRendering="crispEdges">
          <path d={drawing.path} fill="#000" />
        </svg>
      )}
    </div>
  );
}
