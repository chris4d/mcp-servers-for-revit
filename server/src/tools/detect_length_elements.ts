import { z } from "zod";
import { McpServer } from "@modelcontextprotocol/sdk/server/mcp.js";
import { withRevitConnection } from "../utils/ConnectionManager.js";

export function registerDetectLengthElementsTool(server: McpServer) {
  server.tool(
    "detect_length_elements",
    "Audit wall lengths against the along-axis 1/4-inch lattice (the companion to detect_spacing_elements, which measures across the wall instead of along it). Read-only. For each wall it reports which end is free (not joined to another wall, beam or column), the distance that end sits from the lattice, the resulting length, and whether that resulting length is actually a clean multiple of the quantum. That last distinction matters: snapping the free end to a grid-anchored lattice gives a clean length only when the retained end is already on that lattice. Use this before fix_length_elements to choose between datum 'grid' and datum 'fixedEnd'.",
    {
      elementIds: z
        .union([z.array(z.number()), z.string()])
        .optional()
        .describe("List or CSV of wall element IDs to audit. Omit to audit every wall in the document."),
      datum: z
        .enum(["grid", "origin", "fixedEnd"])
        .default("grid")
        .optional()
        .describe(
          "Where the lattice phase comes from. 'grid' (default): the perpendicular grid family - grid 1 anchors X-running walls, grid A anchors Y-running walls. 'origin': multiples of the quantum from the internal origin. 'fixedEnd': anchored at the retained end, so the resulting length is an exact multiple of the quantum."
        ),
      datumGridName: z
        .string()
        .optional()
        .describe("Force a specific datum grid by name (e.g. '1' or 'A'). It must be perpendicular to the wall direction."),
      quantumInches: z
        .number()
        .positive()
        .default(0.25)
        .optional()
        .describe("Lattice step in inches (default 0.25, matching the spacing pass)."),
      connectionToleranceFt: z
        .number()
        .positive()
        .default(0.02)
        .optional()
        .describe("How close another wall's endpoint must be, in feet, to count as connected (default 0.02 = about 1/4 inch)."),
      includeCurtainWalls: z
        .boolean()
        .default(false)
        .optional()
        .describe("When true, also audit single-panel curtain walls (no internal grid lines) as walls. Gridded curtain walls stay skipped as 'curtain-grid'; stacked walls and walls used as curtain panels are never audited (default false)."),
      limit: z
        .number()
        .int()
        .positive()
        .default(50)
        .optional()
        .describe("Maximum number of walls to return, actionable ones first (default 50)."),
    },
    async (args, _extra) => {
      try {
        const response = await withRevitConnection(async (revitClient) => {
          return await revitClient.sendCommand("detect_length_elements", {
            elementIds: args.elementIds,
            datum: args.datum ?? "grid",
            datumGridName: args.datumGridName,
            quantumInches: args.quantumInches ?? 0.25,
            connectionToleranceFt: args.connectionToleranceFt ?? 0.02,
            includeCurtainWalls: args.includeCurtainWalls ?? false,
            limit: args.limit ?? 50,
          });
        });

        return {
          content: [
            {
              type: "text",
              text: JSON.stringify(response, null, 2),
            },
          ],
        };
      } catch (error) {
        return {
          content: [
            {
              type: "text",
              text: `Detect length elements failed: ${
                error instanceof Error ? error.message : String(error)
              }`,
            },
          ],
        };
      }
    }
  );
}
