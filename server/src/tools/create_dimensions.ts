import { z } from "zod";
import { McpServer } from "@modelcontextprotocol/sdk/server/mcp.js";
import { withRevitConnection } from "../utils/ConnectionManager.js";

export function registerCreateDimensionsTool(server: McpServer) {
  server.tool(
    "create_dimensions",
    "Create dimension annotations in the current Revit view. Supports dimensioning between elements (walls, doors, windows) by element IDs, or between two points with automatic reference detection. All coordinates are in millimeters (mm).",
    {
      dimensions: z
        .array(
          z.object({
            startPoint: z
              .object({
                x: z.number().describe("X coordinate in mm"),
                y: z.number().describe("Y coordinate in mm"),
                z: z.number().describe("Z coordinate in mm"),
              })
              .describe("Start point of the dimension line (mm)"),
            endPoint: z
              .object({
                x: z.number().describe("X coordinate in mm"),
                y: z.number().describe("Y coordinate in mm"),
                z: z.number().describe("Z coordinate in mm"),
              })
              .describe("End point of the dimension line (mm)"),
            linePoint: z
              .object({
                x: z.number().describe("X coordinate in mm"),
                y: z.number().describe("Y coordinate in mm"),
                z: z.number().describe("Z coordinate in mm"),
              })
              .optional()
              .describe(
                "Location of the dimension line itself (mm). Overrides lineOffsetMm when supplied."
              ),
            lineOffsetMm: z
              .number()
              .optional()
              .default(304.8)
              .describe(
                "Offset (mm) along +Y from the start/end midpoint when linePoint is omitted (default 304.8 = 1 ft). Raise it for legibility at large view scales."
              ),
            referenceSearchRadiusMm: z
              .number()
              .positive()
              .optional()
              .default(1524)
              .describe(
                "Auto reference detection: max distance (mm) from a start/end point to a candidate element when elementIds is empty (default 1524 = 5 ft). Raise it when dimensioning to geometry that sits further from the picked points."
              ),
            elementIds: z
              .array(z.number())
              .optional()
              .describe(
                "Element IDs to dimension between. If provided, references are extracted from these elements. If empty, references are auto-detected at start/end points"
              ),
            dimensionType: z
              .string()
              .optional()
              .default("Linear")
              .describe(
                "Dimension type (default: 'Linear')"
              ),
            dimensionStyleId: z
              .number()
              .optional()
              .default(-1)
              .describe(
                "Element ID of the dimension style to apply. -1 for default style"
              ),
            viewId: z
              .number()
              .optional()
              .default(-1)
              .describe(
                "Element ID of the view to create the dimension in. -1 for active view"
              ),
          })
        )
        .describe("Array of dimensions to create"),
    },
    async (args, extra) => {
      const params = {
        dimensions: args.dimensions,
      };

      try {
        const response = await withRevitConnection(async (revitClient) => {
          return await revitClient.sendCommand("create_dimensions", params);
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
              text: `Dimension creation failed: ${
                error instanceof Error ? error.message : String(error)
              }`,
            },
          ],
        };
      }
    }
  );
}
