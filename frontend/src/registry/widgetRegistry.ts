import type { ComponentType } from 'react';
import { LyricWidget } from '../widgets/lyric/LyricWidget';
import { SongCardWidget } from '../widgets/song-card/SongCardWidget';
import { IslandWidget } from '../widgets/island/IslandWidget';

export interface WidgetDescriptor {
  id: string;
  title: string;
  route: string;
  defaultBounds: { x: number; y: number; width: number; height: number };
  defaultVisible: boolean;
  defaultHoverAutoHide: boolean;
  participatesInTopHide: boolean;
  subscribedTopics: string[];
  component: ComponentType;
}

export const WIDGET_REGISTRY: WidgetDescriptor[] = [
  {
    id: 'lyric',
    title: '桌面歌词',
    route: 'lyric',
    defaultBounds: { x: 1335, y: 205, width: 565, height: 800 },
    defaultVisible: true,
    defaultHoverAutoHide: false,
    participatesInTopHide: false,
    subscribedTopics: ['config:full', 'music:*', 'sensor:luminance', 'fonts:custom'],
    component: LyricWidget,
  },
  {
    id: 'song',
    title: '顶部音乐与耳机卡片',
    route: 'song',
    defaultBounds: { x: 1335, y: 35, width: 565, height: 140 },
    defaultVisible: true,
    defaultHoverAutoHide: true,
    participatesInTopHide: true,
    subscribedTopics: ['config:full', 'music:*', 'sensor:audio', 'sensor:battery'],
    component: SongCardWidget,
  },
  {
    id: 'island',
    title: '顶部灵动岛',
    route: 'island',
    defaultBounds: { x: 0, y: 0, width: 620, height: 236 },
    defaultVisible: true,
    defaultHoverAutoHide: false,
    participatesInTopHide: true,
    subscribedTopics: ['config:full', 'music:*', 'sensor:audio', 'sensor:battery', 'island:*'],
    component: IslandWidget,
  },
];

export function findWidgetByRoute(route: string): WidgetDescriptor | undefined {
  const normalized = route.replace(/^#?\/?/, '').split('?')[0].trim().toLowerCase();
  return WIDGET_REGISTRY.find((w) => w.route.toLowerCase() === normalized);
}
