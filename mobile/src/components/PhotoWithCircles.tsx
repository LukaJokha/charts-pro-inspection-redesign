import { useState } from "react";
import { Image, View } from "react-native";
import Svg, { Circle, Ellipse as SvgEllipse, Text as SvgText } from "react-native-svg";
import { badgePosition, ellipseToPixels, type Ellipse } from "@inspection/shared";
import { useImageHeaders, useServices } from "../services";
import { colors } from "./ui";

export interface Mark {
  id: string;
  n: number | string;
  ellipse: Ellipse;
  uncertain: boolean;
  rejected?: boolean;
}

/**
 * A photo preview with the AI's ellipses drawn by react-native-svg. Coordinates
 * are 0–1 of the oriented photo; the shared geometry turns them into pixels of
 * the displayed size.
 */
export function PhotoWithCircles(props: {
  projectId: string;
  photo: { id: string; previewWidth: number; previewHeight: number };
  marks: Mark[];
  selectedId?: string | null;
  onSelect?: (id: string) => void;
}) {
  const { auth } = useServices();
  const headers = useImageHeaders();
  const [width, setWidth] = useState(0);
  const aspect = (props.photo.previewHeight || 1200) / (props.photo.previewWidth || 1600);
  const size = { width, height: width * aspect };
  const badge = 11;
  return (
    <View onLayout={(e) => setWidth(e.nativeEvent.layout.width)} style={{ width: "100%" }} testID="photo">
      {width > 0 && (
        <View style={{ width: size.width, height: size.height, backgroundColor: "#111", borderRadius: 8, overflow: "hidden" }}>
          <Image
            source={{ uri: `${auth.serverUrl}/api/v1/projects/${props.projectId}/photos/${props.photo.id}/preview`, headers }}
            style={{ width: size.width, height: size.height }}
            resizeMode="stretch"
            accessibilityLabel="Inspection photo"
          />
          <Svg width={size.width} height={size.height} style={{ position: "absolute", left: 0, top: 0 }}>
            {props.marks.map((m, i) => {
              const p = ellipseToPixels(m.ellipse, size);
              const b = badgePosition(m.ellipse, size, badge);
              const selected = props.selectedId === m.id;
              const color = m.rejected ? "#9ca3af" : colors.red;
              return [
                <SvgEllipse
                  key={`${m.id}-${i}-e`}
                  testID="finding-circle"
                  cx={p.cx}
                  cy={p.cy}
                  rx={p.rx}
                  ry={p.ry}
                  stroke={color}
                  strokeWidth={selected ? 4 : 2.5}
                  strokeDasharray={m.uncertain || m.rejected ? "8 6" : undefined}
                  fill="none"
                  onPress={props.onSelect ? () => props.onSelect!(m.id) : undefined}
                />,
                m.n !== "" ? <Circle key={`${m.id}-${i}-c`} cx={b.x} cy={b.y} r={badge} fill={m.uncertain ? "#f5a524" : color} /> : null,
                m.n !== "" ? (
                  <SvgText key={`${m.id}-${i}-t`} x={b.x} y={b.y + 4} fill="#fff" fontSize={12} fontWeight="bold" textAnchor="middle">
                    {String(m.n)}
                  </SvgText>
                ) : null,
              ];
            })}
          </Svg>
        </View>
      )}
    </View>
  );
}
