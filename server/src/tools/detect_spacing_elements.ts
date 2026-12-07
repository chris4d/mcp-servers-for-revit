import { z } from "zod";
import { McpServer } from "@modelcontextprotocol/sdk/server/mcp.js";
import { withRevitConnection } from "../utils/ConnectionManager.js";

export function registerDetectSpacingElementsTool(server: McpServer) {
  server.tool(
    "detect_spacing_elements",
    "Audit walls and structural beams against the perpendicular regularized grid lattice (default 1/4-inch). Reports every measured element, split into on-lattice, off-lattice-movable, and off-lattice-immovable with the reason each immovable one is excluded (pinned, hosted, joined, dimension-constrained, in a group, non-basic wall, too short, no matching grid family). Also echoes the lattice datum: per grid direction family, the phase and the spread between that family's grids. Elements sitting exactly half a quantum from two lattice lines are flagged Ambiguous. Use the same quantumInches as fix_spacing_elements.",
    {
      limit: z
        .number()
        .int()
        .positive()
        .default(50)
        .optional()
        .describe("Maximum number of candidate elements to return (default 50)"),
      quantumInches: z
        .number()
        .positive()
        .default(0.25)
        .optional()
        .describe(
          "Lattice step in inches (default 0.25 = 1/4\"). Must match the quantumInches you intend to pass to fix_spacing_elements, or the reported offsets describe a different lattice than the one the fixer snaps to."
        ),
    },
    async (args, _extra) => {
      try {
        const response = await withRevitConnection(async (revitClient) => {
          return await revitClient.sendCommand("detect_spacing_elements", {
            limit: args.limit ?? 50,
            quantumInches: args.quantumInches ?? 0.25,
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
              text: `Detect spacing elements failed: ${
                error instanceof Error ? error.message : String(error)
              }`,
            },
          ],
        };
      }
    }
  );
}
