import fs from "fs";
import path from "path";
import { fileURLToPath } from "url";

export const EXPORTS_DIR = path.resolve(
  path.dirname(fileURLToPath(import.meta.url)),
  "../../exports",
);

export interface SavedCsv {
  csv: string;
  filePath: string;
  fileName: string;
  fileUri: string;
}

export function toCsv(rows: string[][]): string {
  return rows.map((row) => row.map(csvCell).join(",")).join("\n");
}

export function csvCell(value: string): string {
  if (/[",\n\r]/.test(value)) {
    return `"${value.replace(/"/g, '""')}"`;
  }
  return value;
}

/** Writes the CSV with a BOM so Excel opens Cyrillic names correctly. */
export function writeCsv(csv: string, baseName: string, directory = EXPORTS_DIR): SavedCsv {
  const fileName = `${baseName}-${fileStamp()}.csv`;
  const filePath = path.join(directory, fileName);
  fs.mkdirSync(directory, { recursive: true });
  fs.writeFileSync(filePath, `\uFEFF${csv}`, "utf8");
  return { csv, filePath, fileName, fileUri: pathToFileUri(filePath) };
}

export function fileStamp(): string {
  const now = new Date();
  const part = (value: number) => String(value).padStart(2, "0");
  return [
    now.getFullYear(),
    part(now.getMonth() + 1),
    part(now.getDate()),
    "-",
    part(now.getHours()),
    part(now.getMinutes()),
    part(now.getSeconds()),
  ].join("");
}

export function pathToFileUri(filePath: string): string {
  const resolved = path.resolve(filePath).replace(/\\/g, "/");
  return encodeURI(`file:///${resolved}`);
}
