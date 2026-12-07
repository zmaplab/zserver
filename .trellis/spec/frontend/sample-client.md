# Web sample clients

`src/Web/` consists of static HTML entry points and JavaScript modules bundled by Parcel. It is an OpenLayers sample for WMS/WMTS/XYZ, not a React/Vue application despite the old `package.json` name. There are no components, hooks, TypeScript or frontend test framework to imitate.

`src/Web/wms.js` reads the `source` URL parameter, selects a published Layer name, builds an OpenLayers `TileWMS` source and places it in a `Map` with projection and tile grid. `src/Web/wmts.js` configures WMTS matrix IDs and OpenLayers tile sources. Keep a sample's URL, projection, matrix set and published Layer consistent with the service contract. Make protocol examples usable without changing the backend's request semantics. Existing hard-coded localhost and external endpoints are sample defaults, not production configuration guidance.

`src/Web/package.json` provides `npm run dev` and `npm run build` using Parcel; there is no lint or automated browser suite. For frontend changes, build the sample and manually smoke-test the affected map/protocol requests.
