'use client';

import React, { createContext, useContext, useMemo, useRef, useState, useSyncExternalStore } from 'react';
import {
  FluentProvider,
  RendererProvider,
  SSRProvider,
  createDOMRenderer,
  renderToStyleElements,
  tokens,
  webDarkTheme,
  webLightTheme,
} from '@fluentui/react-components';
import { useServerInsertedHTML } from 'next/navigation';

export type ThemeChoice = 'auto' | 'light' | 'dark';

interface ThemeContextValue {
  choice: ThemeChoice;
  resolved: 'light' | 'dark';
  setChoice: (next: ThemeChoice) => void;
}

const ThemeContext = createContext<ThemeContextValue>({
  choice: 'auto',
  resolved: 'light',
  setChoice: () => {},
});

export function useLumiereTheme() {
  return useContext(ThemeContext);
}

const COOKIE_NAME = 'lumiere_theme';

function subscribeColorScheme(callback: () => void) {
  const mq = window.matchMedia('(prefers-color-scheme: dark)');
  mq.addEventListener('change', callback);
  return () => mq.removeEventListener('change', callback);
}

function getSystemDarkSnapshot() {
  return window.matchMedia('(prefers-color-scheme: dark)').matches;
}

function getSystemDarkServerSnapshot() {
  return false;
}

export function Providers({
  children,
  initialChoice,
}: {
  children: React.ReactNode;
  initialChoice: ThemeChoice;
}) {
  const [renderer] = useState(() => createDOMRenderer());
  const didRenderRef = useRef(false);
  const [choice, setChoiceState] = useState<ThemeChoice>(initialChoice);

  const systemDark = useSyncExternalStore(
    subscribeColorScheme,
    getSystemDarkSnapshot,
    getSystemDarkServerSnapshot,
  );

  const setChoice = (next: ThemeChoice) => {
    setChoiceState(next);
    try {
      localStorage.setItem(COOKIE_NAME, next);
      document.cookie = `${COOKIE_NAME}=${next}; max-age=31536000; path=/; SameSite=Lax`;
    } catch { }
  };

  const resolved: 'light' | 'dark' =
    choice === 'dark' ? 'dark' : choice === 'light' ? 'light' : systemDark ? 'dark' : 'light';

  const activeTheme = useMemo(
    () => (resolved === 'dark' ? webDarkTheme : webLightTheme),
    [resolved],
  );

  useServerInsertedHTML(() => {
    if (didRenderRef.current) return null;
    didRenderRef.current = true;
    return <>{renderToStyleElements(renderer)}</>;
  });

  const ctxValue = useMemo(
    () => ({ choice, resolved, setChoice }),
    [choice, resolved],
  );

  return (
    <ThemeContext.Provider value={ctxValue}>
      <RendererProvider renderer={renderer}>
        <SSRProvider>
          <FluentProvider
            theme={activeTheme}
            style={{
              minHeight: '100vh',
              backgroundColor: tokens.colorNeutralBackground2,
              color: tokens.colorNeutralForeground1,
              backgroundImage:
                resolved === 'dark'
                  ? 'radial-gradient(circle at 16% 8%, rgba(255, 107, 44, 0.12) 0%, transparent 42%), radial-gradient(circle at 84% 10%, rgba(71, 158, 245, 0.14) 0%, transparent 40%)'
                  : 'radial-gradient(circle at 16% 8%, rgba(255, 107, 44, 0.08) 0%, transparent 42%), radial-gradient(circle at 84% 10%, rgba(15, 108, 189, 0.09) 0%, transparent 40%)',
              backgroundAttachment: 'fixed',
            }}
          >
            {children}
          </FluentProvider>
        </SSRProvider>
      </RendererProvider>
    </ThemeContext.Provider>
  );
}
