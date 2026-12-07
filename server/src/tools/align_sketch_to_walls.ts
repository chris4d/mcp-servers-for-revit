import { z } from "zod";
import { McpServer } from "@modelcontextprotocol/sdk/server/mcp.js";
import { withRevitConnection } from "../utils/ConnectionManager.js";

export function registerAlignSketchToWallsTool(server: McpServer) {
  server.tool(
    "align_sketch_to_walls",
    "Align straight floor sketch edges onto nearby parallel wall faces. Each matched edge is translated perpendicular onto the face and the sketch loop is re-closed by exact ray-ray intersection, so no gaps or self-intersections are introduced. Walls are never modified. Use previewOnly to report what would move without changing the model. Edges already on the face, outside tolerance, not parallel, or grazing a wall end are skipped and reported.",
    {
      hostIds: z
        .union([z.array(z.number()), z.string()])
        .optional()
        .describe("List or CSV of floor element IDs to process. Omit to scan all floors."),
      wallIds: z
        .union([z.array(z.number()), z.string()])
        .optional()
        .describe("Optional list or CSV of wall IDs to use as alignment targets. Omit to use all walls."),
      categories: z
        .union([z.array(z.string()), z.string()])
        .optional()
        .describe("Sketch-based host categories to process. Defaults to all supported (currently Floor only)."),
      toleranceInches: z
        .number()
        .positive()
        .default(1.0)
        .optional()
        .describe("Maximum perpendicular distance from a sketch edge to a wall face, in inches (default 1.0)."),
      maxAngleDeg: z
        .number()
        .positive()
        .max(45)
        .default(1.0)
        .optional()
        .describe("Maximum angular difference between a sketch edge and a wall face for it to be considered parallel, in degrees (default 1.0). Edges are translated, never rotated."),
      minOverlapInches: z
        .number()
        .nonnegative()
        .default(6.0)
        .optional()
        .describe("Minimum lateral overlap between a sketch edge and the wall's extent, in inches (default 6.0)."),
      maxMoveInches: z
        .number()
        .positive()
        .default(1.0)
        .optional()
        .describe("Safety cap on how far any sketch vertex may move, in inches. Elements exceeding it are skipped (default 1.0)."),
      previewOnly: z
        .boolean()
        .default(false)
        .optional()
        .describe("When true, report what would be aligned without modifying the model (default false)."),
      includeNearMisses: z
        .boolean()
        .default(true)
        .optional()
        .describe("When true, also report edges that are just outside tolerance (up to 3x) so the tolerance can be tuned (default true)."),
      includeWallEnds: z
        .boolean()
        .default(false)
        .optional()
        .describe("When true, also treat the end caps of free wall ends as targets. Ends joined to another wall, butting into one, or buried in a column are never targets (default false)."),
      endToleranceInches: z
        .number()
        .positive()
        .default(0.5)
        .optional()
        .describe("Maximum perpendicular distance from a sketch edge to a wall end cap, in inches (default 0.5). Tighter than toleranceInches because a large gap at a wall end is more likely a deliberate setback."),
      maxElements: z
        .number()
        .int()
        .positive()
        .default(50)
        .optional()
        .describe("Maximum number of host elements to process in a single run (default 50)."),
      alreadyAlignedInches: z
        .number()
        .min(0)
        .default(0.01)
        .optional()
        .describe("Below this distance an edge counts as already on the face and is reported AlreadyAligned instead of moved, in inches (default 0.01). Raise it to stop the tool nudging edges you consider close enough."),
      ambiguityInches: z
        .number()
        .min(0)
        .default(0.01)
        .optional()
        .describe("Two opposing faces within this distance of an edge make the match ambiguous, so the edge is skipped rather than guessed, in inches (default 0.01). Raise it to skip more thin-wall cases."),
      minSegmentInches: z
        .number()
        .positive()
        .default(0.0625)
        .optional()
        .describe("Shortest sketch segment allowed after re-closure, in inches (default 0.0625 = 1/16\"). A solution that would collapse a segment below this skips the host."),
    },
    async (args, _extra) => {
      try {
        const response = await withRevitConnection(async (revitClient) => {
          return await revitClient.sendCommand("align_sketch_to_walls", {
            hostIds: args.hostIds,
            wallIds: args.wallIds,
            categories: args.categories,
            toleranceInches: args.toleranceInches ?? 1.0,
            maxAngleDeg: args.maxAngleDeg ?? 1.0,
            minOverlapInches: args.minOverlapInches ?? 6.0,
            maxMoveInches: args.maxMoveInches ?? 1.0,
            previewOnly: args.previewOnly ?? false,
            includeNearMisses: args.includeNearMisses ?? true,
            includeWallEnds: args.includeWallEnds ?? false,
            endToleranceInches: args.endToleranceInches ?? 0.5,
            maxElements: args.maxElements ?? 50,
            alreadyAlignedInches: args.alreadyAlignedInches ?? 0.01,
            ambiguityInches: args.ambiguityInches ?? 0.01,
            minSegmentInches: args.minSegmentInches ?? 0.0625,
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
              text: `Align sketch to walls failed: ${
                error instanceof Error ? error.message : String(error)
              }`,
            },
          ],
        };
      }
    }
  );
}
