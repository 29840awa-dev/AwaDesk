import { StrictMode } from 'react';
import { createRoot } from 'react-dom/client';
import { ipcClient } from './bridge/ipc';
import App from './App';
import './index.css';

ipcClient.init();

createRoot(document.getElementById('root')!).render(
  <StrictMode>
    <App />
  </StrictMode>
);
