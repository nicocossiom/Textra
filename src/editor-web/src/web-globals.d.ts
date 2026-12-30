interface Window {
  invokeCSharpAction?: (body: string) => void;
  chrome?: { webview?: {postMessage(data: string): void} };
}
