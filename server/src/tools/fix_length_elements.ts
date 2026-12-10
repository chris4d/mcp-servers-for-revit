import { z } from "zod";
import { McpServer } from "@modelcontextprotocol/sdk/server/mcp.js";
import { withRevitConnection } from "../utils/ConnectionManager.js";

export function registerFixLengthElementsTool(server: McpServer) {
  server.tool(
    "fix_length_elements",
    "Quantize wall lengths onto the along-axis 1/4-inch lattice by moving ONLY the end that is not connected to another wall, beam or column. The other end is never touched, so a wall with a joined end keeps that join. Walls are only shortened or lengthened along their own axis; nothing is rotated or moved sideways. Coincident walls (the same line on two levels) are moved together, or held back if they cannot move identically. Every committed move returns an undo record (DxFt/DyFt) that reverses it exactly. Use previewOnly first: it returns the full match report without opening a transaction.",
    {
      elementIds: z
        .union([z.array(z.number()), z.string()])
        .optional()
        .describe("List or CSV of wall element IDs to quantize. Omit to scan every wall (10-12 IDs per call is recommended in large models)."),
      datum: z
        .enum(["grid", "origin", "fixedEnd"])
        .default("grid")
        .optional()
        .describe(
          "Where the lattice phase comes from. 'grid' (default): the perpendicular grid family, so the free end lands on the grid-anchored lattice. 'origin': multiples of the quantum from the internal origin. 'fixedEnd': anchored at the retained end, which guarantees the resulting LENGTH is an exact multiple of the quantum even when the retained end is off the lattice."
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
        .describe("Lattice step in inches (default 0.25)."),
      rounding: z
        .enum(["nearest", "shrink", "grow"])
        .default("nearest")
        .optional()
        .describe("'nearest' moves the free end to the closest lattice line; 'shrink' and 'grow' only ever shorten or lengthen the wall (default nearest)."),
      endPolicy: z
        .enum(["auto", "p0", "p1"])
        .default("auto")
        .optional()
        .describe("'auto' moves whichever end is free (both free: p1); 'p0'/'p1' force an end and skip walls where that end is connected (default auto)."),
      maxMoveInches: z
        .number()
        .positive()
        .default(1.0)
        .optional()
        .describe("Safety cap on how far an endpoint may move, in inches. Walls exceeding it are skipped (default 1.0)."),
      previewOnly: z
        .boolean()
        .default(false)
        .optional()
        .describe("When true, report what would move without modifying the model (default false)."),
      ignoreDimensionConstraints: z
        .boolean()
        .default(false)
        .optional()
        .describe("When true, do not skip walls referenced by a dimension. The dimension may then be silently altered - prefer running dimensioned walls by hand (default false)."),
      includeGrouped: z
        .boolean()
        .default(false)
        .optional()
        .describe("When true, also process walls inside model groups. Moving one edits the group definition for every instance (default false)."),
      includeCurtainWalls: z
        .boolean()
        .default(false)
        .optional()
        .describe("When true, also audit single-panel curtain walls (no internal grid lines) as walls. Gridded curtain walls stay skipped as 'curtain-grid' because moving an end reflows panels and mullions; stacked walls and walls used as curtain panels are never audited (default false)."),
      insertClearanceFt: z
        .number()
        .nonnegative()
        .default(1.0)
        .optional()
        .describe("A wall is skipped when a hosted door or window sits within this distance (feet) of the moving end (default 1.0)."),
      connectionToleranceFt: z
        .number()
        .positive()
        .default(0.02)
        .optional()
        .describe("How close another wall's endpoint must be, in feet, to count as connected (default 0.02 = about 1/4 inch)."),
      maxElements: z
        .number()
        .int()
        .positive()
        .default(200)
        .optional()
        .describe("Maximum number of walls to move in a single run (default 200)."),
    },
    async (args, _extra) => {
      try {
        const response = await withRevitConnection(async (revitClient) => {
          return await revitClient.sendCommand("fix_length_elements", {
            elementIds: args.elementIds,
            datum: args.datum ?? "grid",
            datumGridName: args.datumGridName,
            quantumInches: args.quantumInches ?? 0.25,
            rounding: args.rounding ?? "nearest",
            endPolicy: args.endPolicy ?? "auto",
            maxMoveInches: args.maxMoveInches ?? 1.0,
            previewOnly: args.previewOnly ?? false,
            ignoreDimensionConstraints: args.ignoreDimensionConstraints ?? false,
            includeGrouped: args.includeGrouped ?? false,
            includeCurtainWalls: args.includeCurtainWalls ?? false,
            insertClearanceFt: args.insertClearanceFt ?? 1.0,
            connectionToleranceFt: args.connectionToleranceFt ?? 0.02,
            maxElements: args.maxElements ?? 200,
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
              text: `Fix length elements failed: ${
                error instanceof Error ? error.message : String(error)
              }`,
            },
          ],
        };
      }
    }
  );
}
