# Lists the slowest tests of a CI test job from its trx files, and fails when a project that every share runs ran no
# test: dotnet test passes when a filter matches nothing, so a share whose filter went wrong would otherwise pass
# without testing. It ends with the time each namespace took, which is what the shares in ci.yml are balanced by.
#
#   python3 test-times.py <trx glob to list> <trx glob that must hold results>
#
# The second glob is the API tests' own: every share runs some of them (the engine tests run in one sqlite share only,
# so pooling them in would hide an API share that ran nothing).
import collections
import glob
import sys
import xml.etree.ElementTree as ET

RESULT = '{http://microsoft.com/schemas/VisualStudio/TeamTest/2010}UnitTestResult'


def results(pattern):
    rows = []
    for path in glob.glob(pattern):
        for r in ET.parse(path).getroot().iter(RESULT):
            h, m, s = r.get('duration', '0:0:0').split(':')
            rows.append((int(h) * 3600 + int(m) * 60 + float(s), r.get('testName')))
    return rows


listed, required = sys.argv[1], sys.argv[2]
rows = results(listed)
for seconds, name in sorted(rows, reverse=True)[:30]:
    print(f'{seconds:8.1f} s  {name}')
print(f'{len(rows)} results, {sum(s for s, _ in rows):.0f} s in all')

# A theory's name carries its arguments, which may hold dots, so they are cut off before the last two parts (class, test).
areas = collections.Counter()
for seconds, name in rows:
    areas['.'.join(name.split('(')[0].split('.')[:-2])] += seconds
for area, seconds in areas.most_common():
    print(f'{seconds:8.0f} s  {area}')

if not results(required):
    print(f'::error::No test matching {required} ran in this job. Check its share filter (.github/scripts/test-filter.sh).')
    sys.exit(1)
