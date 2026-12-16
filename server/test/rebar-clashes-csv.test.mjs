import assert from "node:assert/strict";
import fs from "node:fs";
import os from "node:os";
import path from "node:path";
import test from "node:test";
import { toRebarClashesCsv, writeRebarClashesCsv } from "../build/tools/read/find_rebar_clashes.js";

const rebar = (id, barIndex) => ({
  id,
  mark: "К-1",
  barType: "12 A500",
  diameterMm: 13.9,
  barIndex,
  hostId: 500,
  hostCategory: "Каркас несущий",
  hostName: "Балка, 300x600",
  source: "Host",
});

const report = {
  projectName: "House",
  projectPath: "C:\\Models\\house.rvt",
  settings: {},
  summary: { clashes: 2, truncated: false },
  clashes: [
    {
      kind: "rebar-rebar",
      severity: "hard",
      depthMm: 6.2,
      gapMm: null,
      barContacts: 4,
      rebar: rebar(101, 0),
      other: rebar(202, 3),
      point: { x: 1.5, y: 2, z: 3.25 },
    },
    {
      kind: "rebar-element",
      severity: "hard",
      depthMm: 110,
      gapMm: null,
      barContacts: 1,
      rebar: rebar(101, 2),
      other: {
        id: 9001,
        category: "Трубы",
        name: "Pipe Types: Steel",
        source: "MEP.rvt",
        linkInstanceId: 77,
      },
      point: { x: 0, y: 0, z: 0 },
    },
  ],
};

test("rebar clashes become one CSV row per clash", () => {
  const lines = toRebarClashesCsv(report).split("\n");
  assert.equal(lines.length, 3);
  assert.ok(lines[0].startsWith("kind,severity,depthMm,gapMm,barContacts,rebarId"));
  assert.equal(
    lines[1],
    "rebar-rebar,hard,6.2,,4,101,К-1,12 A500,13.9,0,500,Каркас несущий,202,Каркас несущий,12 A500,Host,,3,1.5,2,3.25",
  );
  assert.equal(
    lines[2],
    "rebar-element,hard,110,,1,101,К-1,12 A500,13.9,2,500,Каркас несущий,9001,Трубы,Pipe Types: Steel,MEP.rvt,77,,0,0,0",
  );
});

test("empty report keeps the header", () => {
  const csv = toRebarClashesCsv({ ...report, clashes: [] });
  assert.equal(csv.split("\n").length, 1);
});

test("rebar clash CSV is written with a BOM", () => {
  const dir = fs.mkdtempSync(path.join(os.tmpdir(), "rebar-clashes-"));
  const saved = writeRebarClashesCsv(report, dir);
  assert.match(saved.fileName, /^rebar-clashes-\d{8}-\d{6}\.csv$/);
  const bytes = fs.readFileSync(saved.filePath, "utf8");
  assert.equal(bytes.charCodeAt(0), 0xfeff);
  assert.equal(bytes.slice(1), saved.csv);
});
