# Frontend third-party notices

The platform source uses the repository Apache-2.0 license. Third-party dependencies retain their own licenses; authoritative versions are in `pnpm-lock.yaml`.

## MapLibre GL JS

MapLibre GL JS 6.16.0 is used only by map and visualization views. It is distributed under BSD-3-Clause. The complete upstream copyright and license notices, including bundled upstream notices, are preserved in [maplibre-gl.txt](apps/console/public/licenses/maplibre-gl.txt) and shipped with the console at `/licenses/maplibre-gl.txt`.

Upstream source and security reporting: [MapLibre GL JS](https://github.com/maplibre/maplibre-gl-js).

## Basemap data and service

The default style uses [OpenFreeMap](https://openfreemap.org/), OpenMapTiles and OpenStreetMap data. Data attribution is rendered by the native map control and must remain visible. OpenStreetMap data uses the [Open Database License](https://www.openstreetmap.org/copyright). Self-hosted or replacement styles must retain all source-required attribution and comply with the chosen provider's terms. No proprietary map SDK or private API key is bundled.

The runtime service can be replaced without migrating the WGS84 location storage. The platform code license does not relicense map data or third-party styles.

## TDesign

TDesign React 1.18.6 supplies the shared table pagination. TDesign Icons React is a transitive dependency. Both use MIT, and their copyright/permission notices are shipped as [tdesign-react.txt](apps/console/public/licenses/tdesign-react.txt) and [tdesign-icons-react.txt](apps/console/public/licenses/tdesign-icons-react.txt). TDesign is an upstream dependency; the 微言物联网平台 mark and name are this product's own assets.

Official source: [Tencent TDesign React](https://github.com/Tencent/tdesign-react).
