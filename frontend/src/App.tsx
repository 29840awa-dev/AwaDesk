import React, { useEffect, useState } from 'react';
import { findWidgetByRoute } from './registry/widgetRegistry';
import { SettingsApp } from './settings/SettingsApp';

function getCurrentHashRoute(): string {
  const hash = window.location.hash || '#/lyric';
  return hash.replace(/^#\/?/, '') || 'lyric';
}

export const App: React.FC = () => {
  const [route, setRoute] = useState<string>(getCurrentHashRoute);

  useEffect(() => {
    const onHashChange = () => setRoute(getCurrentHashRoute());
    window.addEventListener('hashchange', onHashChange);
    return () => window.removeEventListener('hashchange', onHashChange);
  }, []);

  const normalized = route.split('?')[0].trim().toLowerCase();
  if (normalized === 'settings') {
    return <SettingsApp />;
  }

  const descriptor = findWidgetByRoute(route);
  if (!descriptor) {
    return null;
  }

  const WidgetComponent = descriptor.component;
  return <WidgetComponent />;
};

export default App;
