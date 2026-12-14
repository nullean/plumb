import './style.css'

type Note = { id: string; title: string; archived: boolean }

const app = document.querySelector<HTMLElement>('#app')!

// the API's answers are written out by hand here: there is no generated client yet
async function list() {
    const response = await fetch('/api/notes', { headers: { Accept: 'application/json' } })
    const notes: Note[] = await response.json()
    const items = notes.map((note) => {
        const item = document.createElement('li')
        item.textContent = note.archived ? `${note.title} (archived)` : note.title
        return item
    })
    const ul = document.createElement('ul')
    ul.append(...items)
    app.replaceChildren(ul)
}

function create() {
    const form = document.createElement('form')
    form.innerHTML = `<label>Title <input name="title" /></label> <button>Create</button><p role="alert"></p>`
    form.addEventListener('submit', async (event) => {
        event.preventDefault()
        const response = await fetch('/api/notes', {
            method: 'POST',
            headers: { Accept: 'application/json', 'Content-Type': 'application/json' },
            body: JSON.stringify({ title: new FormData(form).get('title') }),
        })
        if (response.ok) return go('/')
        const problem: { errors?: Record<string, string[]>; title: string } = await response.json()
        form.querySelector('p')!.textContent = Object.values(problem.errors ?? {}).flat().join(' ') || problem.title
    })
    app.replaceChildren(form)
}

// the browser owns the routes: /new is answered with index.html by MapSpa
function route() {
    return location.pathname === '/new' ? create() : list()
}

function go(path: string) {
    history.pushState(null, '', path)
    return route()
}

document.querySelector('nav')!.addEventListener('click', (event) => {
    const link = (event.target as Element).closest('a')
    if (!link) return
    event.preventDefault()
    void go(link.getAttribute('href')!)
})
addEventListener('popstate', () => void route())
void route()
