import Svg, { Circle, Path, Rect } from 'react-native-svg';

/** The app's mark, as on the website's sign-in page. */
export function Mark() {
  return (
    <Svg width={52} height={56} viewBox="11 8 44 48" accessible={false} style={{ marginBottom: 14 }}>
      <Rect x={13} y={12} width={9.5} height={40} rx={4.75} fill="#dff1ec" />
      <Path d="M30 13.5A18.5 18.5 0 0 1 30 50.5" fill="none" stroke="#dff1ec" strokeOpacity={0.5} strokeWidth={9.5} />
      <Path d="M30 13.5A18.5 18.5 0 0 1 44.17 43.89" fill="none" stroke="#dff1ec" strokeWidth={9.5} />
      <Circle cx={31} cy={32} r={5} fill="#dff1ec" />
    </Svg>
  );
}
