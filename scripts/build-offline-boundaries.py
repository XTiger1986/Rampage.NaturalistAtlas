"""Build the simplified GeoJSON boundary assets used by the offline basemap."""

import argparse
import csv
import gzip
import hashlib
import json
import re
import unicodedata
from collections import defaultdict
from concurrent.futures import ThreadPoolExecutor
from pathlib import Path

from shapely import from_wkb
from shapely.geometry import mapping, shape


REPO = Path(__file__).resolve().parents[1]
ASSET_DIR = REPO / 'Rampage.NaturalistAtlas.Web/src/map/data'
SEED_DIR = REPO / 'documents/DatabaseTablesDesign/NaturalistAtlas.TablesDesign'
OVERTURE_RELEASE = '2026-11-18.0'
OVERTURE_AREAS = f's3://overturemaps-us-west-2/release/{OVERTURE_RELEASE}/theme=divisions/type=division_area/*.parquet'
# Overture indexes these directory entries under distinct area codes.
AREA_CODES = {'hong-kong': 'HK', 'macao': 'MO', 'taipei': 'TW', 'kaohsiung': 'TW'}
NAMED_METROPOLISES = {'beijing', 'tianjin', 'shanghai', 'chongqing', 'tokyo', 'taipei', 'kaohsiung'}


def natural_earth_features(directory, layer):
    path = directory / f'ne_10m_{layer}.geojson'
    return json.loads(path.read_text(encoding='utf-8'))['features']


def line_feature(geometry, tolerance, **properties):
    if geometry is None:
        return None
    simplified = geometry.simplify(tolerance)
    if simplified.is_empty or simplified.geom_type not in {'LineString', 'MultiLineString'}:
        return None

    def round_line(line):
        points = []
        for longitude, latitude in line:
            point = [round(longitude, 4), round(latitude, 4)]
            if not points or point != points[-1]:
                points.append(point)
        return points

    result = mapping(simplified)
    lines = [result['coordinates']] if result['type'] == 'LineString' else result['coordinates']
    compact = [line for coordinates in lines if len(line := round_line(coordinates)) > 1]
    if not compact:
        return None
    if len(compact) == 1:
        result = {'type': 'LineString', 'coordinates': compact[0]}
    else:
        result = {'type': 'MultiLineString', 'coordinates': compact}
    return {'type': 'Feature', 'properties': properties, 'geometry': result}


def write_geojson(name, features):
    features = [feature for feature in features if feature is not None]
    rows = [json.dumps(feature, ensure_ascii=False, separators=(',', ':')) for feature in features]
    data = ('{"type":"FeatureCollection","features":[\n' + ',\n'.join(rows) + '\n]}\n').encode('utf-8')
    destination = ASSET_DIR / f'world-{name}-boundaries.json'
    temporary = destination.with_suffix('.json.tmp')
    temporary.write_bytes(data)
    temporary.replace(destination)
    print(f'{name}: {len(features)} features, {len(data):,} bytes, {len(gzip.compress(data)):,} gzip bytes')


def national_and_regional(directory):
    countries = []
    regions = []
    for layer in ('admin_0_boundary_lines_land', 'admin_0_boundary_lines_disputed_areas', 'admin_0_boundary_lines_map_units'):
        for feature in natural_earth_features(directory, layer):
            if not feature['geometry']:
                continue
            properties = feature['properties']
            fields = {key.upper(): value for key, value in properties.items()}
            kind = fields.get('FCLASS_CN') or fields.get('FEATURECLA') or ''
            geometry = shape(feature['geometry'])
            if kind.startswith('International boundary'):
                countries.append(line_feature(geometry, 0.012, kind='international'))
            elif kind.startswith(('Disputed', 'Indefinite', 'Indeterminant', 'Line of control', 'Elusive frontier')):
                countries.append(line_feature(geometry, 0.012, kind='disputed'))
            elif kind in {'Admin-1 boundary', 'Map unit boundary'}:
                regions.append(line_feature(geometry, 0.01))

    for feature in natural_earth_features(directory, 'admin_1_states_provinces_lines'):
        fields = feature['properties']
        kind = fields.get('FCLASS_CN') or fields.get('FEATURECLA')
        if feature['geometry'] and kind in {'Admin-1 boundary', 'Admin-1 region boundary', 'Admin-1 statistical boundary'}:
            regions.append(line_feature(shape(feature['geometry']), 0.01))

    write_geojson('national', countries)
    write_geojson('region', regions)


def sql_seed_rows(path):
    for line in path.read_text(encoding='utf-8-sig').splitlines():
        match = re.fullmatch(r'\((\d+,.*)\)[,;]', line.strip())
        if match:
            yield next(csv.reader([match[1]], quotechar="'", skipinitialspace=True))


def catalog_cities():
    countries = {
        row[0]: row[1].upper()
        for row in sql_seed_rows(SEED_DIR / '202609221300001.SEED-geo_country_province.sql')
        if len(row) == 7
    }
    for path in sorted(SEED_DIR.glob('*.SEED-geo_city_*.sql')):
        for row in sql_seed_rows(path):
            _, country, _, name, english, slug, west, south, east, north, enabled = row
            if enabled != '1':
                continue
            west, south, east, north = map(float, (west, south, east, north))
            yield slug, AREA_CODES.get(slug, countries[country]), name, english, (west + east) / 2, (south + north) / 2, east - west, north - south


def normalized_names(*names):
    keys = set()
    for name in names:
        if not name:
            continue
        decomposed = unicodedata.normalize('NFKD', name.casefold())
        plain = ''.join(character for character in decomposed if not unicodedata.combining(character)).strip()
        municipal = plain.removeprefix('city of ').removesuffix(' metropolitan municipality').removesuffix(' municipality').removesuffix(' city').removesuffix('市')
        keys.update(''.join(character for character in value if character.isalnum()) for value in (plain, municipal))
    return keys - {''}


def overture_connection(remote, httpfs_extension):
    import duckdb

    connection = duckdb.connect(config={'threads': 4})
    if remote:
        if httpfs_extension:
            connection.load_extension(str(httpfs_extension.resolve()))
        else:
            connection.install_extension('httpfs')
            connection.load_extension('httpfs')
        connection.execute("SET s3_region='us-west-2'")
        connection.execute('SET http_timeout = 90')
        connection.execute('SET http_retries = 2')
    return connection


def overture_city_boundaries(path, httpfs_extension, cache_dir):
    catalog = {row[0]: row for row in catalog_cities()}
    source = Path(path).read_text(encoding='utf-8-sig').splitlines() if path.endswith('.txt') else path
    remote = any(item.startswith(('s3://', 'https://')) for item in ([source] if isinstance(source, str) else source))
    with overture_connection(remote, httpfs_extension) as connection:
        connection.execute('SET threads = 12')
        connection.execute('CREATE TEMP TABLE city_catalog (slug VARCHAR, country VARCHAR, lng DOUBLE, lat DOUBLE)')
        connection.executemany('INSERT INTO city_catalog VALUES (?, ?, ?, ?)', [
            (slug, country, lng, lat) for slug, country, _, _, lng, lat, _, _ in catalog.values()
        ])
        records = connection.execute('''
            SELECT a.filename, a.file_row_number, a.file_row_group_number, a.country, a.subtype, a.admin_level,
                   a.names.primary, a.names.common, a.bbox, c.slug
            FROM read_parquet(?, file_row_number = true) AS a
            LEFT JOIN city_catalog AS c ON a.country = c.country
                AND c.lng BETWEEN a.bbox.xmin - 0.25 AND a.bbox.xmax + 0.25
                AND c.lat BETWEEN a.bbox.ymin - 0.25 AND a.bbox.ymax + 0.25
            WHERE a.is_land AND (
                (a.country = 'CN' AND a.subtype = 'county' AND a.admin_level = 2)
                OR (c.slug IS NOT NULL AND (
                    a.subtype IN ('locality', 'localadmin', 'county', 'region')
                    OR (c.slug IN ('hong-kong', 'macao') AND a.subtype = 'dependency')
                ))
            )
            ''', [source]).fetchall()
        print(f'Overture: read {len(records):,} candidate areas', flush=True)

        prefectures = {}
        best_by_city = {}
        groups = {}
        priority = {'localadmin': 0, 'locality': 1, 'county': 2, 'region': 3, 'dependency': 4}
        for filename, row_number, group, country, subtype, level, name, translations, bbox, slug in records:
            source_row = filename, row_number
            groups[source_row] = group
            mainland_prefecture = country == 'CN' and subtype == 'county' and level == 2
            if mainland_prefecture:
                prefectures[source_row] = (name, country)
            if not slug:
                continue
            _, _, local, english, lng, lat, width, height = catalog[slug]
            alias = {'macao': 'Macau', 'yili': 'Ili Kazakh Autonomous Prefecture'}.get(slug)
            if not (normalized_names(local, english, alias) & normalized_names(name, *(translations or {}).values())):
                continue
            area_width = bbox['xmax'] - bbox['xmin']
            area_height = bbox['ymax'] - bbox['ymin']
            metropolis = (subtype == 'region' and slug in NAMED_METROPOLISES) or subtype == 'dependency'
            if not (mainland_prefecture or metropolis) and (area_width > max(1.2, 8 * width) or area_height > max(1.2, 8 * height)):
                continue
            contains_center = bbox['xmin'] <= lng <= bbox['xmax'] and bbox['ymin'] <= lat <= bbox['ymax']
            distance = abs(lng - (bbox['xmin'] + bbox['xmax']) / 2) + abs(lat - (bbox['ymin'] + bbox['ymax']) / 2)
            # Prefer the mainland prefecture and the four province-level municipalities to same-name urban polygons.
            rank = -1 if mainland_prefecture or metropolis else priority[subtype]
            score = rank, not contains_center, distance, source_row
            if slug not in best_by_city or score < best_by_city[slug][0]:
                best_by_city[slug] = score, source_row, name, country

        selected = {row: {'name': name, 'country': country} for row, (name, country) in prefectures.items()}
        for slug, (_, source_row, name, country) in sorted(best_by_city.items()):
            selected[source_row] = {'name': name, 'country': country, 'slug': slug}
        print(f'Overture: selected {len(prefectures)} Chinese prefectures and matched {len(best_by_city)}/{len(catalog)} catalog cities', flush=True)
        print('Unmatched catalog cities: ' + ', '.join(sorted(catalog.keys() - best_by_city.keys())), flush=True)

    by_group = defaultdict(dict)
    for (filename, row_number), properties in selected.items():
        by_group[filename, groups[filename, row_number]][row_number] = properties

    cache_dir.mkdir(parents=True, exist_ok=True)
    jobs = sorted(by_group.items())
    print(f'Overture: extracting {len(jobs)} Parquet row groups', flush=True)
    with ThreadPoolExecutor(max_workers=4) as workers:
        batches = workers.map(lambda job: extract_overture_group(job, cache_dir, remote, httpfs_extension), jobs)
        write_geojson('city', (feature for batch in batches for feature in batch))


def extract_overture_group(job, cache_dir, remote, httpfs_extension):
    from duckdb import IOException

    (filename, group), selected = job
    marker = json.dumps([filename, group, selected], sort_keys=True)
    cache_file = cache_dir / f'{hashlib.sha256(marker.encode()).hexdigest()}.json'
    if cache_file.exists():
        return json.loads(cache_file.read_text(encoding='utf-8'))

    # Both Overture mirrors hold the same Parquet files and row addresses.
    s3 = 's3://overturemaps-us-west-2/'
    azure = 'https://overturemapswestus2.blob.core.windows.net/'
    primary = filename.replace(s3, azure)
    secondary = filename.replace(azure, s3)
    row_numbers = ','.join(map(str, selected))
    with overture_connection(remote, httpfs_extension) as connection:
        query = f'''
            SELECT file_row_number, ST_AsWKB(geometry)
            FROM read_parquet(?, file_row_number = true)
            WHERE file_row_group_number = ? AND file_row_number IN ({row_numbers})
            ORDER BY file_row_number
            '''
        try:
            rows = connection.execute(query, [primary, group]).fetchall()
        except IOException:
            if primary == secondary:
                raise
            rows = connection.execute(query, [secondary, group]).fetchall()

    if len(rows) != len(selected):
        raise ValueError(f'Missing Overture rows in {filename}, group {group}')
    features = [line_feature(from_wkb(wkb).boundary, 0.0025, **selected[row_number]) for row_number, wkb in rows]
    temp_file = cache_file.with_suffix('.tmp')
    temp_file.write_text(json.dumps(features, ensure_ascii=False), encoding='utf-8')
    temp_file.replace(cache_file)
    return features


def main():
    parser = argparse.ArgumentParser(description=__doc__)
    parser.add_argument('natural_earth', type=Path, help='Directory of Natural Earth v5.1.2 GeoJSON source files')
    parser.add_argument('--overture', default=OVERTURE_AREAS, help='Overture division_area GeoParquet path, glob, or .txt list of mirror URLs')
    parser.add_argument('--httpfs-extension', type=Path, help='Path to a preinstalled DuckDB-compatible httpfs extension')
    parser.add_argument('--cache-dir', type=Path, default=REPO / 'artifacts/offline-boundaries', help='Working cache for extracted row groups')
    args = parser.parse_args()
    national_and_regional(args.natural_earth)
    overture_city_boundaries(args.overture, args.httpfs_extension, args.cache_dir)


if __name__ == '__main__':
    main()
