import type { McpServer } from "@modelcontextprotocol/sdk/server/mcp.js";
import { registerSelectElementsTool } from "./select_elements.js";

export { registerSelectElementsTool } from "./select_elements.js";

export function registerTools(server: McpServer): void {
  registerSelectElementsTool(server);
}
