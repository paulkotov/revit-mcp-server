import { McpServer } from "@modelcontextprotocol/sdk/server/mcp.js";
import { z } from "zod";
import { withRevitConnection } from "../../utils/ConnectionManager.js";

interface SelectResult {
  selected: number[];
  missing: number[];
  zoomed: boolean;
  activeView: string | null;
}

export function registerSelectElementsTool(server: McpServer) {
  server.registerTool(
    "select-elements",
    {
      description: [
        "Select elements of the active Revit document by id and zoom the active view to them.",
        "Call this when the user wants to see or review elements in Revit, for example a clash found by find-rebar-clashes.",
        "Only ids from the host model work. Elements inside Revit links cannot be selected; for a rebar-element clash with a linked element pass the rebar id only.",
        "It changes only the selection and the view, never the model.",
        "Report which ids were selected, which were not found, and whether the view zoomed.",
      ].join(" "),
      inputSchema: z.object({
        elementIds: z.array(z.number().int()).min(1).describe("Host-model element ids to select."),
        zoom: z
          .boolean()
          .optional()
          .describe("Zoom the active view to the elements. Default true."),
      }),
    },
    async (input) => {
      const result = await withRevitConnection<SelectResult>("revit.selectElements", input);
      return { content: [{ type: "text", text: JSON.stringify(result, null, 2) }] };
    },
  );
}
