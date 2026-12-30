import { StrictMode } from "react";
import { createRoot } from "react-dom/client";
import "./index.css";
import App from "./App";
import NotchApp from "./NotchApp";

const params = new URLSearchParams(window.location.search);
const isNotch = params.get("view") === "notch";
document.documentElement.setAttribute("data-view", isNotch ? "notch" : "studio");

createRoot(document.getElementById("root")!).render(
  <StrictMode>
    {isNotch ? <NotchApp /> : <App />}
  </StrictMode>,
);
