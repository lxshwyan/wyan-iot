import { describe, expect, it } from 'vitest';
import { createVisualizationWidgets, packWidgets, placeWidget, parseVisualizationImport, visualizationStyles } from './visualization-layout';
import { hasCoordinates, mapFeatures } from './map-data';

describe('configurable visualization data', () => {
  it('packs every starter within twelve columns without overlaps or invented telemetry', () => {
    for (const [style] of visualizationStyles) {
      const widgets = createVisualizationWidgets(style); const cells = new Set<string>();
      for (const widget of widgets) {
        expect(widget.x + widget.width).toBeLessThanOrEqual(12);
        expect(widget.configuration).toEqual({});
        for (let x = widget.x; x < widget.x + widget.width; x++) for (let y = widget.y; y < widget.y + widget.height; y++) {
          expect(cells.has(`${x},${y}`)).toBe(false); cells.add(`${x},${y}`);
        }
      }
      const resized = packWidgets(widgets.map((widget) => ({ ...widget, width: 12 })));
      expect(resized[1]!.y).toBe(resized[0]!.height);
    }
  });
  it('retains manually positioned widgets and resolves collisions during drag and resize', () => {
    const widgets = createVisualizationWidgets('Operations'); const target = widgets[0]!;
    const moved = placeWidget(widgets, target.widgetId, { x: 6, y: 8, width: 6, height: 3 });
    expect(moved[0]).toMatchObject({ x: 6, y: 8, width: 6, height: 3 });
    const resized = placeWidget(moved, target.widgetId, { x: 9, width: 12, height: 5 });
    expect(resized[0]).toMatchObject({ x: 0, width: 12 });
    const occupied = new Set<string>();
    for (const widget of resized) for (let x = widget.x; x < widget.x + widget.width; x++) for (let y = widget.y; y < widget.y + widget.height; y++) { expect(occupied.has(`${x},${y}`)).toBe(false); occupied.add(`${x},${y}`); }
    expect(JSON.parse(JSON.stringify(moved))[0]).toMatchObject({ x: 6, y: 8 });
  });
  it('imports a new copy with fresh widget ids and rejects arbitrary executable/unknown widgets', () => {
    const widgets = createVisualizationWidgets('Operations');
    const imported = parseVisualizationImport({ schemaVersion: 'iot.visualization.v1', name: '真实设备', style: 'Operations', widgets });
    expect(imported.widgets[0]!.widgetId).not.toBe(widgets[0]!.widgetId);
    expect(() => parseVisualizationImport({ schemaVersion: 'v0' })).toThrow();
    expect(() => parseVisualizationImport({ schemaVersion: 'iot.visualization.v1', name: 'x', style: 'Operations', widgets: [{ ...widgets[0], type: 'custom-html' }] })).toThrow();
  });
  it('never manufactures pins from missing/invalid data and retains real zero coordinates', () => {
    const rows = [{ deviceId: 'a', longitude: 0, latitude: 0, status: 'Fixed' }, { deviceId: 'b', longitude: null, latitude: null, status: 'Missing' }, { longitude: 999, latitude: 1, status: 'Live' }, { longitude: 1, latitude: 2, status: 'Restricted' }];
    expect(mapFeatures(rows).features).toHaveLength(1);
    expect(mapFeatures(rows).features[0]!.geometry.coordinates).toEqual([0, 0]);
    expect(hasCoordinates({ longitude: 1, latitude: 2, status: 'Stale' })).toBe(true);
    expect(hasCoordinates({ longitude: '1', latitude: '2', status: 'Fixed' })).toBe(false);
  });
});
