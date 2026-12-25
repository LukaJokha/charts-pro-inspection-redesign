import type { NativeStackScreenProps } from "@react-navigation/native-stack";
import type { CaptureLocation } from "./core/captureSession";

export type RootStack = {
  SignIn: undefined;
  Projects: undefined;
  Project: { projectId: string; name: string };
  FloorPlan: { projectId: string; floorId: string; floorName: string };
  FlatRooms: { projectId: string; floorId: string; floorName: string; flatId: string; flatName: string };
  Camera: { location: CaptureLocation };
  Uploads: undefined;
  Review: { projectId: string; visitId: string };
  Reports: { projectId: string };
  Report: { projectId: string; visitId: string };
  FlatHistory: { projectId: string; flatId: string };
};

export type ScreenProps<K extends keyof RootStack> = NativeStackScreenProps<RootStack, K>;
