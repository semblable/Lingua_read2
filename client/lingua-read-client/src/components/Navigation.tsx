import { accountSession, can, isMultiUser } from '../utils/accountSession';
import { signOutAccount } from '../utils/api/accounts';
import React, { useState } from 'react';
import { Navbar, Nav, Container, NavDropdown } from 'react-bootstrap';
import { useNavigate } from 'react-router-dom';
import { LinkContainer } from 'react-router-bootstrap';
import { useAuthStore } from '../utils/store';
import './Navigation.css';


const Navigation = () => {
  const { isAuthenticated, logout, localMode } = useAuthStore();
  const navigate = useNavigate();
  const [expanded, setExpanded] = useState(false);

  const handleLogout = async () => {
    if (isMultiUser()) return signOutAccount();
    await logout();
    navigate('/login');
  };

  return (
    <Navbar collapseOnSelect expanded={expanded} onToggle={setExpanded} expand="lg" className="navbar-custom-bg app-navigation">
      <Container className="app-content-width navbar-content">
        <LinkContainer to="/"><Navbar.Brand>LinguaRead</Navbar.Brand></LinkContainer>
        <Navbar.Toggle aria-controls="basic-navbar-nav" aria-expanded={expanded} />
        <Navbar.Collapse id="basic-navbar-nav">
          <Nav className="me-auto">
            <LinkContainer to="/"><Nav.Link>Home</Nav.Link></LinkContainer>
            {isAuthenticated && (
              <>
                <LinkContainer to="/library"><Nav.Link>Library</Nav.Link></LinkContainer>
                {(!isMultiUser() || can('offline-study')) && <LinkContainer to="/downloads"><Nav.Link>Downloads</Nav.Link></LinkContainer>}

                <NavDropdown title="Add" id="add-content-dropdown">
                  <LinkContainer to="/books/create"><NavDropdown.Item>Add Book</NavDropdown.Item></LinkContainer>
                  <LinkContainer to="/texts/create"><NavDropdown.Item>Add Text</NavDropdown.Item></LinkContainer>
                  {(!isMultiUser() || can('audio')) && <LinkContainer to="/texts/create-audio"><NavDropdown.Item>Add Audio Lesson</NavDropdown.Item></LinkContainer>}
                  {(!isMultiUser() || can('audio')) && <LinkContainer to="/texts/create-batch-audio"><NavDropdown.Item>Batch Audio</NavDropdown.Item></LinkContainer>}
                </NavDropdown>

                <LinkContainer to="/dashboard"><Nav.Link>Dashboard</Nav.Link></LinkContainer>
                <LinkContainer to="/goals"><Nav.Link eventKey="/goals">Goals</Nav.Link></LinkContainer>
                <LinkContainer to="/statistics"><Nav.Link>Statistics</Nav.Link></LinkContainer>
                <LinkContainer to="/terms"><Nav.Link>Terms</Nav.Link></LinkContainer>
                <NavDropdown title="SRS" id="srs-dropdown">
                  <LinkContainer to="/srs"><NavDropdown.Item>Card Review</NavDropdown.Item></LinkContainer>
                  {(!isMultiUser() || can('decks')) && <LinkContainer to="/srs/decks"><NavDropdown.Item>Flashcard decks</NavDropdown.Item></LinkContainer>}
                  {(!isMultiUser() || can('decks')) && <LinkContainer to="/srs/story"><NavDropdown.Item>Story Review</NavDropdown.Item></LinkContainer>}
                  <LinkContainer to={{ pathname: '/statistics', search: '?tab=srs' }}>
                    <NavDropdown.Item>Statistics</NavDropdown.Item>
                  </LinkContainer>
                </NavDropdown>
              </>
            )}
          </Nav>

          <Nav>
            {isAuthenticated && (
              <NavDropdown title={accountSession()?.displayName || 'Account'} id="account-dropdown" align="end">
                <LinkContainer to="/settings"><NavDropdown.Item>User Settings</NavDropdown.Item></LinkContainer>
                {isMultiUser() && <LinkContainer to="/settings/preferences"><NavDropdown.Item>Study settings and integrations</NavDropdown.Item></LinkContainer>}
                {(!isMultiUser() || can('manage-presets')) && <LinkContainer to="/settings/languages"><NavDropdown.Item>Languages</NavDropdown.Item></LinkContainer>}
                {localMode ? <NavDropdown.ItemText>Password-free local mode</NavDropdown.ItemText> : <>
                  <NavDropdown.Divider />
                  <NavDropdown.Item onClick={handleLogout}>{isMultiUser() ? 'Lock and sign out' : 'Logout on all devices'}</NavDropdown.Item>
                </>}
              </NavDropdown>
            )}
          </Nav>
        </Navbar.Collapse>
      </Container>
    </Navbar>
  );
};

export default Navigation;
