import { McpServer } from "@modelcontextprotocol/sdk/server/mcp.js";
import { z } from "zod";
import { withRevitConnection } from "../../utils/ConnectionManager.js";
import { EXPORTS_DIR, toCsv, writeCsv, type SavedCsv } from "../../utils/csvExport.js";

export const REBAR_CLASH_CATEGORIES = [
  "pipes",
  "ducts",
  "conduits",
  "cableTrays",
  "mechanicalEquipment",
  "genericModels",
  "structuralConnections",
  "specialtyEquipment",
] as const;

interface RebarSide {
  id: number;
  mark: string | null;
  barType: string;
  diameterMm: number;
  barIndex: number;
  hostId: number | null;
  hostCategory: string | null;
  hostName: string | null;
  source: string;
}

interface ElementSide {
  id: number;
  category: string;
  name: string;
  source: string;
  linkInstanceId: number | null;
}

export interface RebarClash {
  kind: "rebar-rebar" | "rebar-element";
  severity: "hard" | "soft";
  depthMm: number | null;
  gapMm: number | null;
  barContacts: number;
  rebar: RebarSide;
  other: RebarSide | ElementSide;
  point: { x: number; y: number; z: number };
}

export interface RebarClashReport {
  projectName: string;
  projectPath: string;
  settings: Record<string, unknown>;
  summary: Record<string, unknown> & { clashes: number; truncated: boolean };
  clashes: RebarClash[];
}

/** Geometry checks on a large model take minutes, not seconds. */
const CLASH_TIMEOUT_MS = 10 * 60 * 1000;

const CSV_HEADER = [
  "kind",
  "severity",
  "depthMm",
  "gapMm",
  "barContacts",
  "rebarId",
  "rebarMark",
  "rebarType",
  "rebarDiameterMm",
  "rebarBarIndex",
  "rebarHostId",
  "rebarHostCategory",
  "otherId",
  "otherCategory",
  "otherName",
  "otherSource",
  "otherLinkInstanceId",
  "otherBarIndex",
  "xM",
  "yM",
  "zM",
];

export function registerFindRebarClashesTool(server: McpServer) {
  server.registerTool(
    "find-rebar-clashes",
    {
      description: [
        "Find rebar clashes in the active Revit document. Read-only: the model is not changed.",
        "Call this when the user asks about rebar clashes, collisions or intersections (коллизии арматуры, пересечения арматуры), bars crossing each other, bars hitting pipes, ducts or embedded parts, or bar spacing that is too tight.",
        "Two checks run. Rebar vs rebar: every bar is its centerline with the bar model radius. Bars of two different rebar sets clash (hard) when they overlap by more than toleranceMm.",
        "With clearanceMm > 0 the tool also reports soft clashes: near-parallel bars whose clear gap is below clearanceMm. Crossing bars that only touch are not soft clashes.",
        "Rebar vs elements: bar centerlines are cut with the solids of the chosen categories, in the host model and, by default, in loaded Revit links. depthMm is then the bar length inside the element.",
        "Area and path reinforcement bars are included. Rebar in linked models is not checked.",
        "Results are grouped: one row per pair of rebar sets, or per rebar set and element. barContacts counts the individual bars that touch; depthMm, gapMm, barIndex and point are those of the worst contact.",
        "point is in meters in project internal coordinates.",
        "Leave all parameters out for a full check against pipes, ducts, conduits and cable trays.",
        "Use elementIds or useSelection only when the user names elements or says 'selected'. Ids may be rebar or their hosts (a beam, a wall); the scoped rebar is still checked against all other rebar.",
        "The tool writes the full result to a CSV file. Present the summary, then the top clashes as a markdown table (kind, severity, depthMm or gapMm, rebar id and type, host, other element), and give the CSV path.",
        "If summary.truncated is true, say that only the first maxResults clashes were returned.",
        "Mention skipped counts and unloaded links when they are not zero. To show a clash in Revit, call select-elements with the rebar id and, for host elements, the other id.",
      ].join(" "),
      inputSchema: z.object({
        checkRebar: z.boolean().optional().describe("Check rebar against rebar. Default true."),
        categories: z
          .array(z.enum(REBAR_CLASH_CATEGORIES))
          .optional()
          .describe(
            "Element groups to check rebar against. Default: pipes, ducts, conduits, cableTrays. Pass [] to skip the element check.",
          ),
        includeLinks: z
          .boolean()
          .optional()
          .describe("Also check elements in loaded Revit links (MEP models). Default true."),
        toleranceMm: z
          .number()
          .min(0)
          .max(1000)
          .optional()
          .describe("Ignore overlaps of this depth or less, in mm. Default 1."),
        clearanceMm: z
          .number()
          .min(0)
          .max(1000)
          .optional()
          .describe(
            "Minimum clear gap between near-parallel bars, in mm. Default 0 (no soft clashes). Use only when the user gives a spacing requirement.",
          ),
        includeSameSet: z
          .boolean()
          .optional()
          .describe("Also compare bars inside one rebar set. Default false."),
        elementIds: z
          .array(z.number().int())
          .optional()
          .describe("Limit the check to these rebar ids or rebar host ids."),
        useSelection: z
          .boolean()
          .optional()
          .describe("Limit the check to the rebar or hosts selected in Revit."),
        maxResults: z
          .number()
          .int()
          .min(1)
          .max(5000)
          .optional()
          .describe("Maximum clashes returned and written to CSV. Default 500."),
      }),
    },
    async (input) => {
      const report = await withRevitConnection<RebarClashReport>(
        "revit.findRebarClashes",
        input,
        CLASH_TIMEOUT_MS,
      );
      const saved = writeRebarClashesCsv(report);
      const { clashes, ...head } = report;
      return {
        content: [
          {
            type: "text",
            text: [
              `CSV file ready to download: ${saved.filePath}`,
              "",
              JSON.stringify(head, null, 2),
              "",
              clashes.length === 0 ? "No clashes found." : saved.csv,
            ].join("\n"),
          },
          {
            type: "resource_link",
            uri: saved.fileUri,
            name: saved.fileName,
            mimeType: "text/csv",
            description: "Download the rebar clash report CSV",
          },
        ],
      };
    },
  );
}

export function toRebarClashesCsv(report: RebarClashReport): string {
  const rows: string[][] = [CSV_HEADER];
  for (const clash of report.clashes ?? []) {
    const other = clash.other;
    const otherIsRebar = clash.kind === "rebar-rebar";
    const otherRebar = otherIsRebar ? (other as RebarSide) : null;
    const otherElement = otherIsRebar ? null : (other as ElementSide);
    rows.push([
      clash.kind,
      clash.severity,
      text(clash.depthMm),
      text(clash.gapMm),
      text(clash.barContacts),
      text(clash.rebar.id),
      text(clash.rebar.mark),
      text(clash.rebar.barType),
      text(clash.rebar.diameterMm),
      text(clash.rebar.barIndex),
      text(clash.rebar.hostId),
      text(clash.rebar.hostCategory),
      text(other.id),
      otherRebar ? (otherRebar.hostCategory ?? "Rebar") : text(otherElement?.category),
      otherRebar ? otherRebar.barType : text(otherElement?.name),
      text(other.source),
      text(otherElement?.linkInstanceId),
      otherRebar ? text(otherRebar.barIndex) : "",
      text(clash.point?.x),
      text(clash.point?.y),
      text(clash.point?.z),
    ]);
  }
  return toCsv(rows);
}

export function writeRebarClashesCsv(report: RebarClashReport, directory = EXPORTS_DIR): SavedCsv {
  return writeCsv(toRebarClashesCsv(report), "rebar-clashes", directory);
}

function text(value: string | number | null | undefined): string {
  return value == null ? "" : String(value);
}
