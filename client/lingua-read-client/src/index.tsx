import React from 'react';
import ReactDOM from 'react-dom/client';
import { createBrowserRouter, RouterProvider } from 'react-router-dom';
import 'bootstrap/dist/css/bootstrap.min.css';
// Self-hosted fonts + icons (previously render-blocking CDN <link>s in index.html).
// Weights mirror the old Google Fonts request; Lora also ships italics for reader text.
import 'bootstrap-icons/font/bootstrap-icons.min.css';
import './index.css';
import App from './App';
import ErrorBoundary from './components/ErrorBoundary';

const router = createBrowserRouter([
  { path: '*', element: <ErrorBoundary><App /></ErrorBoundary> },
]);

const rootElement = document.getElementById('root');
if (!rootElement) throw new Error('Root element #root not found');
const root = ReactDOM.createRoot(rootElement);
root.render(
  <React.StrictMode>
    <RouterProvider router={router} />
  </React.StrictMode>
);
