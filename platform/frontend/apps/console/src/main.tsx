import { StrictMode } from 'react';
import { createRoot } from 'react-dom/client';
import 'tdesign-react/es/style/index.css';
import '@iot-platform/design-tokens';
import '@iot-platform/themes';
import './styles.css';
import './components/tdesign-console.css';
import { App } from './App';
import './components/console-visual.css';

const container = document.getElementById('root');

if (!container) {
  throw new Error('Application root element was not found.');
}

createRoot(container, {
  onRecoverableError: (error) => console.error('React recovered from an error.', error),
}).render(
  <StrictMode>
    <App />
  </StrictMode>,
);

if (import.meta.env.PROD && 'serviceWorker' in navigator) {
  window.addEventListener('load', () => {
    void navigator.serviceWorker.register('/sw.js').catch((error: unknown) => {
      console.warn('PWA service worker registration failed.', error);
    });
  });
}
