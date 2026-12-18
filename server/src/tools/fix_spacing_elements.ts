import { z } from "zod";
import { McpServer } from "@modelcontextprotocol/sdk/server/mcp.js";
import { withRevitConnection } from "../utils/ConnectionManager.js";

export function registerFixSpacingElementsTool(server: McpServer) {
  server.tool(
    "fix_spacing_elements",
    "Regularize perpendicular spacing of walls and structural beams onto a lattice relative to grids, with live iterative self-correction. The lattice step is quantumInches (default 0.25 = 1/4\"). Elements sitting exactly half a quantum from two lattice lines are reported AMBIGUOUS rather than guessed, unless rounding is 'lower'/'upper'.",
    {
      elementIds: z
        .union([z.array(z.number()), z.string()])
        .describe("List or CSV of wall and beam element IDs to snap to grid lattice (10-12 IDs per call recommended for large models)."),
      quantumInches: z
        .number()
        .positive()
        .default(0.25)
        .optional()
        .describe(
          "Lattice step in inches (default 0.25 = 1/4\"). Pass 0.125 for 1/8\", 0.5 for 1/2\", 1 for 1\", etc. Use the same value as detect_spacing_elements so the audit and the fix agree on the lattice. Beware a quantum coarser than the design increment: a deliberate 3/8\" finish build-up is on a 1/8\" lattice but sits at a half-quantum tie on 1/4\", where it is reported AMBIGUOUS instead of being collapsed."
        ),
      rounding: z
        .enum(["nearest", "lower", "upper"])
        .default("nearest")
        .optional()
        .describe(
          "How to resolve a half-quantum tie. 'nearest' (default) reports it as AMBIGUOUS and does not move the element. 'lower'/'upper' move toward -/+ along the wall's canonical normal, which is derived from the wall's own direction and therefore may point -X or -Y for a wall drawn right-to-left or top-to-bottom. The guarantee is consistency - every parallel wall moves the same way in world space - not that 'upper' means +Y."
        ),
      maxMoveInches: z
        .number()
        .positive()
        .default(1.0)
        .optional()
        .describe("Maximum allowed movement in inches before an element is skipped (default 1.0)"),
      previewOnly: z
        .boolean()
        .default(false)
        .optional()
        .describe("When true, report what would move without opening a transaction (default false)."),
    },
    async (args, _extra) => {
      try {
        const response = await withRevitConnection(async (revitClient) => {
          return await revitClient.sendCommand("fix_spacing_elements", {
            elementIds: args.elementIds,
            quantumInches: args.quantumInches ?? 0.25,
            rounding: args.rounding ?? "nearest",
            maxMoveInches: args.maxMoveInches ?? 1.0,
            previewOnly: args.previewOnly ?? false,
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
              text: `Fix spacing elements failed: ${
                error instanceof Error ? error.message : String(error)
              }`,
            },
          ],
        };
      }
    }
  );
}
