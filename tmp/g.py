import sys, io
pat = sys.argv[1]
files = sys.argv[2:]
for f in files:
    try:
        s = io.open(f, encoding='utf-8').read()
    except Exception as e:
        print('SKIP', f, e); continue
    for i, line in enumerate(s.split('\n'), 1):
        if pat in line:
            print(f + ':' + str(i) + ':' + line[:160])
